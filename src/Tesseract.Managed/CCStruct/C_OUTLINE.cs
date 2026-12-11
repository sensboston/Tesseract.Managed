// Port of Tesseract 5.5.5 src/ccstruct/coutln.h and coutln.cpp: the compact outline (C_OUTLINE),
// its flags, the sub-pixel EdgeOffset record and the outline list types.
//
// Not ported:
// - C_OUTLINE::plot and C_OUTLINE::plot_normed: ScrollView drawing, compiled out with
//   GRAPHICS_DISABLED (plot_normed is also the only user of DENORM here).
// - The destructor: the managed arrays and children are collected.
// Everything else is ported, including the functions the corpus never executes (the rotating
// constructor, FakeOutline, reverse, move, RemoveSmallRecursive, IsLegallyNested, render,
// render_outline, ComputeBinaryOffsets).
//
// Notes on fidelity:
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).
// - C_OUTLINE_LIST is an ELIST (singly linked) upstream: IntrusiveForwardList here. The link is
//   not copied by the assignment operator, which is operator_assign (like PDBLK).
// - std::vector<uint8_t> steps is a byte array resized the way vector::resize does (the prefix is
//   kept, new bytes are zero); operator= relies on that when the source has no steps.
// - operator< and operator> are the C# operators < and >.
// - 16 bit intermediates (stepcount, stepindex, destindex, dirdiff) are kept as short and wrap
//   as in C++; coordinates are the 16 bit ICOORD components.

using System;
using System.Collections.Generic;
using Leptonica;
using Tesseract.CCUtil;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;

namespace Tesseract.CCStruct;

/// <summary>coutln.h: C_OUTLINE_FLAGS.</summary>
internal enum C_OUTLINE_FLAGS
{
    COUT_INVERSE, // White on black blob
}

/// <summary>
/// coutln.h: EdgeOffset. The three values needed to compute a more precise edge position and
/// direction; see the long comment in coutln.h.
/// </summary>
internal struct EdgeOffset
{
    internal sbyte offset_numerator;
    internal byte pixel_diff;
    internal byte direction;
}

/// <summary>Compact outline made of 2-bit chain code steps.</summary>
internal sealed class C_OUTLINE : IntrusiveForwardList<C_OUTLINE>.Link
{
    // coutln.h: INTERSECTING (no winding number).
    internal const short INTERSECTING = short.MaxValue;

    // coutln.h: STEP_MASK.
    internal const int STEP_MASK = 3;

    // coutln.h: C_OUTLINE::kMaxOutlineLength.
    internal const int kMaxOutlineLength = 16000;

    // coutln.cpp: C_OUTLINE::step_coords.
    private static readonly ICOORD[] step_coords =
    {
        new ICOORD(-1, 0), new ICOORD(0, -1), new ICOORD(1, 0), new ICOORD(0, 1),
    };

    private TBOX box = new TBOX();                                   // bounding box
    private ICOORD start;                                            // start coord
    private short stepcount;                                         // no of steps
    private ushort flags;                                            // flags about outline (bitset<16>)
    private byte[] steps = Array.Empty<byte>();                      // step array
    private EdgeOffset[]? offsets;                                   // Higher precision edge.
    private readonly C_OUTLINE_LIST children = new C_OUTLINE_LIST(); // child elements

    // coutln.h: C_OUTLINE::C_OUTLINE().
    internal C_OUTLINE()
    {
        stepcount = 0;
        offsets = null;
    }

    // coutln.cpp: C_OUTLINE::C_OUTLINE(CRACKEDGE *startpt, ICOORD bot_left, ICOORD top_right, int16_t length).
    internal C_OUTLINE(CRACKEDGE startpt, ICOORD bot_left, ICOORD top_right, short length)
    {
        box = new TBOX(bot_left, top_right);
        start = startpt.pos;
        offsets = null;
        short stepindex;   // index to step
        CRACKEDGE edgept;  // current point

        stepcount = length; // no of steps
        if (length == 0)
        {
            return;
        }
        // get memory
        steps = ResizeSteps(steps, step_mem());
        edgept = startpt;

        for (stepindex = 0; stepindex < length; stepindex++)
        {
            // set compact step
            set_step(stepindex, edgept.stepdir);
            edgept = edgept.next!;
        }
    }

    // coutln.cpp: C_OUTLINE::C_OUTLINE(ICOORD startpt, DIR128 *new_steps, int16_t length).
    internal C_OUTLINE(ICOORD startpt, DIR128[] new_steps, short length)
    {
        start = startpt;
        offsets = null;
        sbyte dirdiff;     // direction difference
        DIR128 prevdir;    // previous direction
        DIR128 dir;        // current direction
        DIR128 lastdir;    // dir of last step
        TBOX new_box;      // easy bounding
        short stepindex;   // index to step
        short srcindex;    // source steps
        ICOORD pos;        // current position

        pos = startpt;
        stepcount = length; // No. of steps.
        AssertHost(length >= 0, "length >= 0");
        steps = ResizeSteps(steps, step_mem()); // Get memory.

        lastdir = new_steps[length - 1];
        prevdir = lastdir;
        for (stepindex = 0, srcindex = 0; srcindex < length; stepindex++, srcindex++)
        {
            new_box = new TBOX(pos, pos);
            box += new_box;
            // copy steps
            dir = new_steps[srcindex];
            set_step(stepindex, dir);
            dirdiff = dir - prevdir;
            pos += step(stepindex);
            if ((dirdiff == 64 || dirdiff == -64) && stepindex > 0)
            {
                stepindex -= 2; // cancel there-and-back
                prevdir = stepindex >= 0 ? step_dir(stepindex) : lastdir;
            }
            else
            {
                prevdir = dir;
            }
        }
        AssertHost(pos.x() == startpt.x() && pos.y() == startpt.y(), "pos == startpt");
        do
        {
            dirdiff = step_dir(stepindex - 1) - step_dir(0);
            if (dirdiff == 64 || dirdiff == -64)
            {
                start += step(0);
                stepindex -= 2; // cancel there-and-back
                for (int i = 0; i < stepindex; ++i)
                {
                    set_step((short)i, step_dir(i + 1));
                }
            }
        }
        while (stepindex > 1 && (dirdiff == 64 || dirdiff == -64));
        stepcount = stepindex;
        AssertHost(stepcount >= 4, "stepcount >= 4");
    }

    // M3.5 convenience constructor for fixed-chop fragments described as four-connected vectors.
    // The main chain-code constructor remains the canonical implementation for path validation,
    // compact storage, bounding boxes, and cancellation of immediate opposing steps.
    internal C_OUTLINE(ICOORD startpt, IReadOnlyList<ICOORD> edge_steps)
        : this(startpt, ToDirections(edge_steps), checked((short)edge_steps.Count))
    {
    }

    private static DIR128[] ToDirections(IReadOnlyList<ICOORD> edge_steps)
    {
        ArgumentNullException.ThrowIfNull(edge_steps);
        if (edge_steps.Count < 4 || edge_steps.Count > kMaxOutlineLength)
        {
            throw new ArgumentOutOfRangeException(nameof(edge_steps),
                "C_OUTLINE path length must be between four and the upstream maximum.");
        }

        DIR128[] directions = new DIR128[edge_steps.Count];
        ICOORD displacement = default;
        for (int index = 0; index < edge_steps.Count; index++)
        {
            ICOORD step = edge_steps[index];
            int chain_code;
            if (step.x() == -1 && step.y() == 0)
            {
                chain_code = 0;
            }
            else if (step.x() == 0 && step.y() == -1)
            {
                chain_code = 1;
            }
            else if (step.x() == 1 && step.y() == 0)
            {
                chain_code = 2;
            }
            else if (step.x() == 0 && step.y() == 1)
            {
                chain_code = 3;
            }
            else
            {
                throw new ArgumentException("C_OUTLINE steps must be four-connected unit edges.", nameof(edge_steps));
            }
            directions[index] = new DIR128((short)(chain_code << (7 - 2)));
            displacement += step;
        }
        if (displacement != default)
        {
            throw new ArgumentException("C_OUTLINE path must return to its starting coordinate.", nameof(edge_steps));
        }
        return directions;
    }

    // coutln.cpp: C_OUTLINE::C_OUTLINE(C_OUTLINE *srcline, FCOORD rotation).
    internal C_OUTLINE(C_OUTLINE srcline, FCOORD rotation)
    {
        offsets = null;
        TBOX new_box;      // easy bounding
        short stepindex;   // index to step
        short dirdiff;     // direction change
        ICOORD pos;        // current position
        ICOORD prevpos;    // previous dest point

        ICOORD destpos = default;           // destination point
        short destindex = short.MaxValue;   // index to step
        DIR128 dir;                         // coded direction
        byte new_step;

        stepcount = unchecked((short)(srcline.stepcount * 2));
        if (stepcount == 0)
        {
            box = srcline.box;
            box.rotate(rotation);
            return;
        }
        // get memory
        steps = ResizeSteps(steps, step_mem());

        for (int iteration = 0; iteration < 2; ++iteration)
        {
            DIR128 round1 = new DIR128((short)(iteration == 0 ? 32 : 0));
            DIR128 round2 = new DIR128((short)(iteration != 0 ? 32 : 0));
            pos = srcline.start;
            prevpos = pos;
            prevpos.rotate(rotation);
            start = prevpos;
            box = new TBOX(start, start);
            destindex = 0;
            for (stepindex = 0; stepindex < srcline.stepcount; stepindex++)
            {
                pos += srcline.step(stepindex);
                destpos = pos;
                destpos.rotate(rotation);
                while (destpos.x() != prevpos.x() || destpos.y() != prevpos.y())
                {
                    dir = new DIR128(new FCOORD(destpos - prevpos));
                    dir += new DIR128(64); // turn to step style
                    new_step = (byte)dir.get_dir();
                    if ((new_step & 31) != 0)
                    {
                        set_step(destindex++, dir + round1);
                        prevpos += step(destindex - 1);
                        if (destindex < 2 ||
                            ((dirdiff = step_dir(destindex - 1) - step_dir(destindex - 2)) != -64 &&
                             dirdiff != 64))
                        {
                            set_step(destindex++, dir + round2);
                            prevpos += step(destindex - 1);
                        }
                        else
                        {
                            prevpos -= step(destindex - 1);
                            destindex--;
                            prevpos -= step(destindex - 1);
                            set_step((short)(destindex - 1), dir + round2);
                            prevpos += step(destindex - 1);
                        }
                    }
                    else
                    {
                        set_step(destindex++, dir);
                        prevpos += step(destindex - 1);
                    }
                    while (destindex >= 2 &&
                           ((dirdiff = step_dir(destindex - 1) - step_dir(destindex - 2)) == -64 ||
                            dirdiff == 64))
                    {
                        prevpos -= step(destindex - 1);
                        prevpos -= step(destindex - 2);
                        destindex -= 2; // Forget u turn
                    }
                    new_box = new TBOX(destpos, destpos);
                    box += new_box;
                }
            }
            AssertHost(destpos.x() == start.x() && destpos.y() == start.y(), "destpos == start");
            while (destindex > 1)
            {
                dirdiff = step_dir(destindex - 1) - step_dir(0);
                if (dirdiff != 64 && dirdiff != -64)
                {
                    break;
                }
                start += step(0);
                destindex -= 2;
                for (int i = 0; i < destindex; ++i)
                {
                    set_step((short)i, step_dir(i + 1));
                }
            }
            if (destindex >= 4)
            {
                break;
            }
        }
        AssertHost(destindex <= stepcount, "destindex <= stepcount");
        stepcount = destindex;
        destpos = start;
        for (stepindex = 0; stepindex < stepcount; stepindex++)
        {
            destpos += step(stepindex);
        }
        AssertHost(destpos.x() == start.x() && destpos.y() == start.y(), "destpos == start");
    }

    // coutln.cpp: C_OUTLINE::FakeOutline.
    // Build a fake outline, given just a bounding box and append to the list.
    internal static void FakeOutline(TBOX box, C_OUTLINE_LIST outlines)
    {
        C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outlines);
        // Make a C_OUTLINE from the bounds. This is a bit of a hack,
        // as there is no outline, just a bounding box, but it works nicely.
        CRACKEDGE start = new CRACKEDGE();
        start.pos = box.topleft();
        C_OUTLINE outline = new C_OUTLINE(start, box.topleft(), box.botright(), 0);
        ol_it.AddToEnd(outline);
    }

    // coutln.h: C_OUTLINE::flag.
    internal bool flag(C_OUTLINE_FLAGS mask)
    {
        return (flags & (1 << (int)mask)) != 0;
    }

    // coutln.h: C_OUTLINE::set_flag.
    internal void set_flag(C_OUTLINE_FLAGS mask, bool value)
    {
        if (value)
        {
            flags = (ushort)(flags | (1 << (int)mask));
        }
        else
        {
            flags = (ushort)(flags & ~(1 << (int)mask));
        }
    }

    // coutln.h: C_OUTLINE::child.
    internal C_OUTLINE_LIST child()
    {
        return children;
    }

    // coutln.h: C_OUTLINE::bounding_box.
    internal TBOX bounding_box()
    {
        return box;
    }

    // coutln.h: C_OUTLINE::set_step(int16_t, int8_t).
    internal void set_step(short stepindex, sbyte stepdir)
    {
        int shift = stepindex % 4 * 2;
        byte mask = (byte)(3 << shift);
        steps[stepindex / 4] = (byte)(((stepdir << shift) & mask) | (steps[stepindex / 4] & ~mask));
        // squeeze 4 into byte
    }

    // coutln.h: C_OUTLINE::set_step(int16_t, DIR128).
    internal void set_step(short stepindex, DIR128 stepdir)
    {
        // clean it
        sbyte chaindir = (sbyte)(stepdir.get_dir() >> (7 - 2));
        // difference
        set_step(stepindex, chaindir);
        // squeeze 4 into byte
    }

    // coutln.h: C_OUTLINE::pathlength.
    internal int pathlength()
    {
        return stepcount;
    }

    // coutln.h: C_OUTLINE::step_dir. Return step at a given index as a DIR128.
    internal DIR128 step_dir(int index)
    {
        return new DIR128(unchecked((short)(((steps[index / 4] >> (index % 4 * 2)) & STEP_MASK) << (7 - 2))));
    }

    // coutln.h: C_OUTLINE::step. Return the step vector for the given outline position.
    internal ICOORD step(int index)
    {
        return step_coords[chain_code(index)];
    }

    // coutln.h: C_OUTLINE::start_pos.
    internal ICOORD start_pos()
    {
        return start;
    }

    // coutln.h: C_OUTLINE::position_at_index.
    // NOT to be used lightly, as it has to iterate the outline to find out.
    internal ICOORD position_at_index(int index)
    {
        ICOORD pos = start;
        for (int i = 0; i < index; ++i)
        {
            pos += step(i);
        }
        return pos;
    }

    // coutln.h: C_OUTLINE::sub_pixel_pos_at_index.
    internal FCOORD sub_pixel_pos_at_index(ICOORD pos, int index)
    {
        ICOORD step_to_next = step(index);
        FCOORD f_pos = new FCOORD(pos.x() + step_to_next.x() / 2.0f, pos.y() + step_to_next.y() / 2.0f);
        if (offsets != null && offsets[index].pixel_diff > 0)
        {
            float offset = offsets[index].offset_numerator;
            offset /= offsets[index].pixel_diff;
            if (step_to_next.x() != 0)
            {
                f_pos.set_y(f_pos.y() + offset);
            }
            else
            {
                f_pos.set_x(f_pos.x() + offset);
            }
        }
        return f_pos;
    }

    // coutln.h: C_OUTLINE::direction_at_index.
    internal int direction_at_index(int index)
    {
        if (offsets != null && offsets[index].pixel_diff > 0)
        {
            return offsets[index].direction;
        }
        return -1;
    }

    // coutln.h: C_OUTLINE::edge_strength_at_index.
    internal int edge_strength_at_index(int index)
    {
        if (offsets != null)
        {
            return offsets[index].pixel_diff;
        }
        return 1;
    }

    // coutln.h: C_OUTLINE::chain_code.
    internal int chain_code(int index)
    {
        return (steps[index / 4] >> (index % 4 * 2)) & STEP_MASK;
    }

    // coutln.cpp: C_OUTLINE::area. Returns area of self and 1st level children.
    internal int area()
    {
        int stepindex;       // current step
        int total_steps;     // steps to do
        int total;           // total area
        ICOORD pos;          // position of point
        ICOORD next_step;    // step to next pix
        C_OUTLINE_IT it = new C_OUTLINE_IT(children);

        pos = start_pos();
        total_steps = pathlength();
        total = 0;
        for (stepindex = 0; stepindex < total_steps; stepindex++)
        {
            // all intersected
            next_step = step(stepindex);
            if (next_step.x() < 0)
            {
                total += pos.y();
            }
            else if (next_step.x() > 0)
            {
                total -= pos.y();
            }
            pos += next_step;
        }
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            total += it.Data().area(); // add areas of children
        }

        return total;
    }

    // coutln.cpp: C_OUTLINE::perimeter. Total perimeter of self and 1st level children.
    internal int perimeter()
    {
        int total_steps; // Return value.
        C_OUTLINE_IT it = new C_OUTLINE_IT(children);

        total_steps = pathlength();
        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            total_steps += it.Data().pathlength(); // Add perimeters of children.
        }

        return total_steps;
    }

    // coutln.cpp: C_OUTLINE::outer_area. Returns area of self only.
    internal int outer_area()
    {
        int stepindex;       // current step
        int total_steps;     // steps to do
        int total;           // total area
        ICOORD pos;          // position of point
        ICOORD next_step;    // step to next pix

        pos = start_pos();
        total_steps = pathlength();
        if (total_steps == 0)
        {
            return box.area();
        }
        total = 0;
        for (stepindex = 0; stepindex < total_steps; stepindex++)
        {
            // all intersected
            next_step = step(stepindex);
            if (next_step.x() < 0)
            {
                total += pos.y();
            }
            else if (next_step.x() > 0)
            {
                total -= pos.y();
            }
            pos += next_step;
        }

        return total;
    }

    // coutln.cpp: C_OUTLINE::count_transitions.
    // Compute the number of x and y maxes and mins in the outline.
    internal int count_transitions(int threshold)
    {
        bool first_was_max_x;  // what was first
        bool first_was_max_y;
        bool looking_for_max_x; // what is next
        bool looking_for_min_x;
        bool looking_for_max_y; // what is next
        bool looking_for_min_y;
        int stepindex;         // current step
        int total_steps;       // steps to do
                               // current limits
        int max_x, min_x, max_y, min_y;
        int initial_x, initial_y; // initial limits
        int total;                // total changes
        ICOORD pos;               // position of point
        ICOORD next_step;         // step to next pix

        pos = start_pos();
        total_steps = pathlength();
        total = 0;
        max_x = min_x = pos.x();
        max_y = min_y = pos.y();
        looking_for_max_x = true;
        looking_for_min_x = true;
        looking_for_max_y = true;
        looking_for_min_y = true;
        first_was_max_x = false;
        first_was_max_y = false;
        initial_x = pos.x();
        initial_y = pos.y(); // stop uninit warning
        for (stepindex = 0; stepindex < total_steps; stepindex++)
        {
            // all intersected
            next_step = step(stepindex);
            pos += next_step;
            if (next_step.x() < 0)
            {
                if (looking_for_max_x && pos.x() < min_x)
                {
                    min_x = pos.x();
                }
                if (looking_for_min_x && max_x - pos.x() > threshold)
                {
                    if (looking_for_max_x)
                    {
                        initial_x = max_x;
                        first_was_max_x = false;
                    }
                    total++;
                    looking_for_max_x = true;
                    looking_for_min_x = false;
                    min_x = pos.x(); // reset min
                }
            }
            else if (next_step.x() > 0)
            {
                if (looking_for_min_x && pos.x() > max_x)
                {
                    max_x = pos.x();
                }
                if (looking_for_max_x && pos.x() - min_x > threshold)
                {
                    if (looking_for_min_x)
                    {
                        initial_x = min_x; // remember first min
                        first_was_max_x = true;
                    }
                    total++;
                    looking_for_max_x = false;
                    looking_for_min_x = true;
                    max_x = pos.x();
                }
            }
            else if (next_step.y() < 0)
            {
                if (looking_for_max_y && pos.y() < min_y)
                {
                    min_y = pos.y();
                }
                if (looking_for_min_y && max_y - pos.y() > threshold)
                {
                    if (looking_for_max_y)
                    {
                        initial_y = max_y; // remember first max
                        first_was_max_y = false;
                    }
                    total++;
                    looking_for_max_y = true;
                    looking_for_min_y = false;
                    min_y = pos.y(); // reset min
                }
            }
            else
            {
                if (looking_for_min_y && pos.y() > max_y)
                {
                    max_y = pos.y();
                }
                if (looking_for_max_y && pos.y() - min_y > threshold)
                {
                    if (looking_for_min_y)
                    {
                        initial_y = min_y; // remember first min
                        first_was_max_y = true;
                    }
                    total++;
                    looking_for_max_y = false;
                    looking_for_min_y = true;
                    max_y = pos.y();
                }
            }
        }
        if (first_was_max_x && looking_for_min_x)
        {
            if (max_x - initial_x > threshold)
            {
                total++;
            }
            else
            {
                total--;
            }
        }
        else if (!first_was_max_x && looking_for_max_x)
        {
            if (initial_x - min_x > threshold)
            {
                total++;
            }
            else
            {
                total--;
            }
        }
        if (first_was_max_y && looking_for_min_y)
        {
            if (max_y - initial_y > threshold)
            {
                total++;
            }
            else
            {
                total--;
            }
        }
        else if (!first_was_max_y && looking_for_max_y)
        {
            if (initial_y - min_y > threshold)
            {
                total++;
            }
            else
            {
                total--;
            }
        }

        return total;
    }

    // coutln.cpp: C_OUTLINE::operator<. True if the left operand is inside the right one.
    public static bool operator <(C_OUTLINE left, C_OUTLINE other)
    {
        return left.IsInside(other);
    }

    // coutln.h: C_OUTLINE::operator>. Uses the < to do it.
    public static bool operator >(C_OUTLINE left, C_OUTLINE other)
    {
        return other.IsInside(left);
    }

    // coutln.cpp: C_OUTLINE::operator<, body.
    private bool IsInside(C_OUTLINE other)
    {
        short count = 0;   // winding count
        ICOORD pos;        // position of point
        int stepindex;     // index to cstep

        if (!box.overlap(other.box))
        {
            return false; // can't be contained
        }
        if (stepcount == 0)
        {
            return other.box.contains(box);
        }

        pos = start;
        for (stepindex = 0; stepindex < stepcount && (count = other.winding_number(pos)) == INTERSECTING;
             stepindex++)
        {
            pos += step(stepindex); // try all points
        }
        if (count == INTERSECTING)
        {
            // all intersected
            pos = other.start;
            for (stepindex = 0;
                 stepindex < other.stepcount && (count = winding_number(pos)) == INTERSECTING;
                 stepindex++)
            {
                // try other way round
                pos += other.step(stepindex);
            }
            return count == INTERSECTING || count == 0;
        }
        return count != 0;
    }

    // coutln.cpp: C_OUTLINE::winding_number.
    // Returns the winding number of the outline around the given point.
    internal short winding_number(ICOORD point)
    {
        short stepindex;   // index to cstep
        short count;       // winding count
        ICOORD vec;        // to current point
        ICOORD stepvec;    // step vector
        int cross;         // cross product

        vec = start - point; // vector to it
        count = 0;
        for (stepindex = 0; stepindex < stepcount; stepindex++)
        {
            stepvec = step(stepindex); // get the step
                                       // crossing the line
            if (vec.y() <= 0 && vec.y() + stepvec.y() > 0)
            {
                cross = vec * stepvec; // cross product
                if (cross > 0)
                {
                    count++; // crossing right half
                }
                else if (cross == 0)
                {
                    return INTERSECTING; // going through point
                }
            }
            else if (vec.y() > 0 && vec.y() + stepvec.y() <= 0)
            {
                cross = vec * stepvec;
                if (cross < 0)
                {
                    count--; // crossing back
                }
                else if (cross == 0)
                {
                    return INTERSECTING; // illegal
                }
            }
            vec += stepvec; // sum vectors
        }
        return count; // winding number
    }

    // coutln.cpp: C_OUTLINE::turn_direction. Returns the sum direction delta of the outline.
    internal short turn_direction()
    {
        DIR128 prevdir;    // previous direction
        DIR128 dir;        // current direction
        short stepindex;   // index to cstep
        sbyte dirdiff;     // direction difference
        short count;       // winding count

        if (stepcount == 0)
        {
            return 128;
        }
        count = 0;
        prevdir = step_dir(stepcount - 1);
        for (stepindex = 0; stepindex < stepcount; stepindex++)
        {
            dir = step_dir(stepindex);
            dirdiff = dir - prevdir;
            AssertHost(dirdiff == 0 || dirdiff == 32 || dirdiff == -32, "dirdiff in {0, 32, -32}");
            count += dirdiff;
            prevdir = dir;
        }
        AssertHost(count == 128 || count == -128, "count == 128 || count == -128");
        return count; // winding number
    }

    // coutln.cpp: C_OUTLINE::reverse. Reverse the direction of an outline.
    internal void reverse()
    {
        DIR128 halfturn = new DIR128(128 / 2); // amount to shift
        DIR128 stepdir;                        // direction of step
        short stepindex;                       // index to cstep
        short farindex;                        // index to other side
        short halfsteps;                       // half of stepcount

        halfsteps = (short)((stepcount + 1) / 2);
        for (stepindex = 0; stepindex < halfsteps; stepindex++)
        {
            farindex = (short)(stepcount - stepindex - 1);
            stepdir = step_dir(stepindex);
            set_step(stepindex, step_dir(farindex) + halfturn);
            set_step(farindex, stepdir + halfturn);
        }
    }

    // coutln.cpp: C_OUTLINE::move. Move C_OUTLINE (and its children) by vector.
    internal void move(ICOORD vec)
    {
        C_OUTLINE_IT it = new C_OUTLINE_IT(children); // iterator

        box.move(vec);
        start += vec;

        for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
        {
            it.Data().move(vec); // move child outlines
        }
    }

    // coutln.cpp: C_OUTLINE::IsLegallyNested.
    // Returns true if *this and its children are legally nested.
    internal bool IsLegallyNested()
    {
        if (stepcount == 0)
        {
            return true;
        }
        long parent_area = outer_area();
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(children);
        for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
        {
            C_OUTLINE child = child_it.Data();
            if ((long)child.outer_area() * parent_area > 0 || !child.IsLegallyNested())
            {
                return false;
            }
        }
        return true;
    }

    // coutln.cpp: C_OUTLINE::RemoveSmallRecursive.
    // If this outline is smaller than the given min_size, remove it from its list, via it, after
    // checking that it points to this. Otherwise, if any children of this are too small, remove them.
    internal void RemoveSmallRecursive(int min_size, C_OUTLINE_IT it)
    {
        if (box.width() < min_size || box.height() < min_size)
        {
            AssertHost(ReferenceEquals(this, it.Data()), "this == it->data()");
            it.Extract(); // Too small so get rid of it and any children.
        }
        else if (!children.Empty())
        {
            // Search the children of this, deleting any that are too small.
            C_OUTLINE_IT child_it = new C_OUTLINE_IT(children);
            for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
            {
                C_OUTLINE child = child_it.Data();
                child.RemoveSmallRecursive(min_size, child_it);
            }
        }
    }

    // coutln.cpp: ComputeGradient (static helper).
    // Computes the local 2-D gradient (dx, dy) from the 2x2 cell centered on the given (x,y). If
    // the cell would go outside the image, it is padded with white.
    private static void ComputeGradient(uint[] data, int wpl, int x, int y, int width, int height,
                                        out ICOORD gradient)
    {
        int line = y * wpl;
        int pix_x_y = x < width && y < height ? GetDataByte(data, line, wpl, x) : 255;
        int pix_x_prevy = x < width && y > 0 ? GetDataByte(data, line - wpl, wpl, x) : 255;
        int pix_prevx_prevy = x > 0 && y > 0 ? GetDataByte(data, line - wpl, wpl, x - 1) : 255;
        int pix_prevx_y = x > 0 && y < height ? GetDataByte(data, line, wpl, x - 1) : 255;
        gradient = default;
        gradient.set_x(unchecked((short)(pix_x_y + pix_x_prevy - (pix_prevx_y + pix_prevx_prevy))));
        gradient.set_y(unchecked((short)(pix_x_prevy + pix_prevx_prevy - (pix_x_y + pix_prevx_y))));
    }

    // coutln.cpp: EvaluateVerticalDiff (static helper).
    // Evaluates a vertical difference, (x,y) - (x,y-1), returning true if the difference matches
    // diff_sign and updating the best_diff, best_sum, best_y if a new max.
    private static bool EvaluateVerticalDiff(uint[] data, int wpl, int diff_sign, int x, int y,
                                             int height, ref int best_diff, ref int best_sum,
                                             ref int best_y)
    {
        if (y <= 0 || y >= height)
        {
            return false;
        }
        int line = y * wpl;
        int pixel1 = GetDataByte(data, line - wpl, wpl, x);
        int pixel2 = GetDataByte(data, line, wpl, x);
        int diff = (pixel2 - pixel1) * diff_sign;
        if (diff > best_diff)
        {
            best_diff = diff;
            best_sum = pixel1 + pixel2;
            best_y = y;
        }
        return diff > 0;
    }

    // coutln.cpp: EvaluateHorizontalDiff (static helper).
    // Evaluates a horizontal difference, (x,y) - (x-1,y), where y is implied by the input image
    // line (its word offset), returning true if the difference matches diff_sign and updating the
    // best_diff, best_sum, best_x if a new max.
    private static bool EvaluateHorizontalDiff(uint[] data, int line, int wpl, int diff_sign,
                                               int x, int width, ref int best_diff,
                                               ref int best_sum, ref int best_x)
    {
        if (x <= 0 || x >= width)
        {
            return false;
        }
        int pixel1 = GetDataByte(data, line, wpl, x - 1);
        int pixel2 = GetDataByte(data, line, wpl, x);
        int diff = (pixel2 - pixel1) * diff_sign;
        if (diff > best_diff)
        {
            best_diff = diff;
            best_sum = pixel1 + pixel2;
            best_x = x;
        }
        return diff > 0;
    }

    // image.h: Image::getDataByte on the line starting at word offset line (the byte layout of ArrayAccess.GetDataByte).
    private static int GetDataByte(uint[] data, int line, int wpl, int x)
    {
        return (int)((data[line + (x >> 2)] >> (24 - ((x & 3) << 3))) & 0xff);
    }

    // coutln.cpp: C_OUTLINE::ComputeEdgeOffsets.
    // Adds sub-pixel resolution EdgeOffsets for the outline if the supplied pix is 8-bit. Does
    // nothing otherwise.
    internal void ComputeEdgeOffsets(int threshold, Image pix)
    {
        if (pix.Pix == null || pix.Pix.Depth != 8)
        {
            return;
        }
        uint[] data = pix.Pix.Data;
        int wpl = pix.Pix.Wpl;
        int width = pix.Pix.Width;
        int height = pix.Pix.Height;
        bool negative = flag(C_OUTLINE_FLAGS.COUT_INVERSE);
        offsets = new EdgeOffset[stepcount];
        ICOORD pos = start;
        ICOORD prev_gradient;
        ComputeGradient(data, wpl, pos.x(), height - pos.y(), width, height, out prev_gradient);
        for (int s = 0; s < stepcount; ++s)
        {
            ICOORD step_vec = step(s);
            ICOORD pt1 = pos;
            pos += step_vec;
            ICOORD pt2 = pos;
            ICOORD next_gradient;
            ComputeGradient(data, wpl, pos.x(), height - pos.y(), width, height, out next_gradient);
            // Use the sum of the prev and next as the working gradient.
            ICOORD gradient = prev_gradient + next_gradient;
            // best_diff will be manipulated to be always positive.
            int best_diff = 0;
            // offset will be the extrapolation of the location of the greyscale
            // threshold from the edge with the largest difference, relative to the
            // location of the binary edge.
            int offset = 0;
            if (pt1.y() == pt2.y() && Math.Abs((int)gradient.y()) * 2 >= Math.Abs((int)gradient.x()))
            {
                // Horizontal step. diff_sign == 1 indicates black above.
                int diff_sign = (pt1.x() > pt2.x()) == negative ? 1 : -1;
                int x = Math.Min((int)pt1.x(), (int)pt2.x());
                int y = height - pt1.y();
                int best_sum = 0;
                int best_y = y;
                EvaluateVerticalDiff(data, wpl, diff_sign, x, y, height, ref best_diff, ref best_sum,
                                     ref best_y);
                // Find the strongest edge.
                int test_y = y;
                do
                {
                    ++test_y;
                }
                while (EvaluateVerticalDiff(data, wpl, diff_sign, x, test_y, height, ref best_diff,
                                            ref best_sum, ref best_y));
                test_y = y;
                do
                {
                    --test_y;
                }
                while (EvaluateVerticalDiff(data, wpl, diff_sign, x, test_y, height, ref best_diff,
                                            ref best_sum, ref best_y));
                offset = diff_sign * (best_sum / 2 - threshold) + (y - best_y) * best_diff;
            }
            else if (pt1.x() == pt2.x() && Math.Abs((int)gradient.x()) * 2 >= Math.Abs((int)gradient.y()))
            {
                // Vertical step. diff_sign == 1 indicates black on the left.
                int diff_sign = (pt1.y() > pt2.y()) == negative ? 1 : -1;
                int x = pt1.x();
                int y = height - Math.Max((int)pt1.y(), (int)pt2.y());
                int line = y * wpl;
                int best_sum = 0;
                int best_x = x;
                EvaluateHorizontalDiff(data, line, wpl, diff_sign, x, width, ref best_diff,
                                       ref best_sum, ref best_x);
                // Find the strongest edge.
                int test_x = x;
                do
                {
                    ++test_x;
                }
                while (EvaluateHorizontalDiff(data, line, wpl, diff_sign, test_x, width,
                                              ref best_diff, ref best_sum, ref best_x));
                test_x = x;
                do
                {
                    --test_x;
                }
                while (EvaluateHorizontalDiff(data, line, wpl, diff_sign, test_x, width,
                                              ref best_diff, ref best_sum, ref best_x));
                offset = diff_sign * (threshold - best_sum / 2) + (best_x - x) * best_diff;
            }
            offsets[s].offset_numerator = (sbyte)Helpers.ClipToRange<int>(offset, -sbyte.MaxValue, sbyte.MaxValue);
            offsets[s].pixel_diff = (byte)Helpers.ClipToRange<int>(best_diff, 0, byte.MaxValue);
            if (negative)
            {
                gradient = -gradient;
            }
            // Compute gradient angle quantized to 256 directions, rotated by 64 (pi/2)
            // to convert from gradient direction to edge direction.
            offsets[s].direction = (byte)Helpers.Modulo(FCOORD.binary_angle_plus_pi(gradient.angle()) + 64, 256);
            prev_gradient = next_gradient;
        }
    }

    // coutln.cpp: C_OUTLINE::ComputeBinaryOffsets.
    // Adds sub-pixel resolution EdgeOffsets for the outline using only a binary image source.
    // Runs a sliding window of 5 edge steps over the outline, maintaining a count of the number
    // of steps in each of the 4 directions in the window, and a sum of the x or y position of each
    // step (as appropriate to its direction.)
    internal void ComputeBinaryOffsets()
    {
        offsets = new EdgeOffset[stepcount];
        // Count of the number of steps in each direction in the sliding window.
        int[] dir_counts = new int[4];
        // Sum of the positions (y for a horizontal step, x for vertical) in each
        // direction in the sliding window.
        int[] pos_totals = new int[4];
        ICOORD pos = start;
        ICOORD tail_pos = pos;
        // tail_pos is the trailing position, with the next point to be lost from
        // the window.
        tail_pos -= step(stepcount - 1);
        tail_pos -= step(stepcount - 2);
        // head_pos is the leading position, with the next point to be added to the
        // window.
        ICOORD head_pos = tail_pos;
        // Set up the initial window with 4 points in [-2, 2)
        for (int s = -2; s < 2; ++s)
        {
            increment_step(s, 1, ref head_pos, dir_counts, pos_totals);
        }
        for (int s = 0; s < stepcount; pos += step(s++))
        {
            // At step s, s in the middle of [s-2, s+2].
            increment_step(s + 2, 1, ref head_pos, dir_counts, pos_totals);
            int dir_index = chain_code(s);
            ICOORD step_vec = step(s);
            int best_diff = 0;
            int offset = 0;
            // Use only steps that have a count of >=2 OR the strong U-turn with a
            // single d and 2 at d-1 and 2 at d+1 (mod 4).
            if (dir_counts[dir_index] >= 2 ||
                (dir_counts[dir_index] == 1 && dir_counts[Helpers.Modulo(dir_index - 1, 4)] == 2 &&
                 dir_counts[Helpers.Modulo(dir_index + 1, 4)] == 2))
            {
                // Valid step direction.
                best_diff = dir_counts[dir_index];
                int edge_pos = step_vec.x() == 0 ? pos.x() : pos.y();
                // The offset proposes that the actual step should be positioned at
                // the mean position of the steps in the window of the same direction.
                offset = pos_totals[dir_index] - best_diff * edge_pos;
            }
            offsets[s].offset_numerator = (sbyte)Helpers.ClipToRange<int>(offset, -sbyte.MaxValue, sbyte.MaxValue);
            offsets[s].pixel_diff = (byte)Helpers.ClipToRange<int>(best_diff, 0, byte.MaxValue);
            // The direction is just the vector from start to end of the window.
            FCOORD direction = new FCOORD(head_pos.x() - tail_pos.x(), head_pos.y() - tail_pos.y());
            offsets[s].direction = direction.to_direction();
            increment_step(s - 2, -1, ref tail_pos, dir_counts, pos_totals);
        }
    }

    // coutln.cpp: C_OUTLINE::render.
    // Renders the outline to the given pix, with left and top being the coords of the upper-left
    // corner of the pix.
    internal void render(int left, int top, Image pix)
    {
        ICOORD pos = start;
        for (int stepindex = 0; stepindex < stepcount; ++stepindex)
        {
            ICOORD next_step = step(stepindex);
            if (next_step.y() < 0)
            {
                pix.Pix?.Rasterop(0, top - pos.y(), pos.x() - left, 1, L.PIX_NOT(L.PIX_DST), null, 0, 0);
            }
            else if (next_step.y() > 0)
            {
                pix.Pix?.Rasterop(0, top - pos.y() - 1, pos.x() - left, 1, L.PIX_NOT(L.PIX_DST), null, 0, 0);
            }
            pos += next_step;
        }
    }

    // coutln.cpp: C_OUTLINE::render_outline.
    // Renders just the outline to the given pix (no fill), with left and top being the coords of
    // the upper-left corner of the pix.
    internal void render_outline(int left, int top, Image pix)
    {
        ICOORD pos = start;
        for (int stepindex = 0; stepindex < stepcount; ++stepindex)
        {
            ICOORD next_step = step(stepindex);
            if (next_step.y() < 0)
            {
                pix.Pix?.SetPixel(pos.x() - left, top - pos.y(), 1);
            }
            else if (next_step.y() > 0)
            {
                pix.Pix?.SetPixel(pos.x() - left - 1, top - pos.y() - 1, 1);
            }
            else if (next_step.x() < 0)
            {
                pix.Pix?.SetPixel(pos.x() - left - 1, top - pos.y(), 1);
            }
            else if (next_step.x() > 0)
            {
                pix.Pix?.SetPixel(pos.x() - left, top - pos.y() - 1, 1);
            }
            pos += next_step;
        }
    }

    // coutln.cpp: C_OUTLINE::operator=. Assignment - deep copy data.
    internal C_OUTLINE operator_assign(C_OUTLINE source)
    {
        box = source.box;
        start = source.start;
        if (!children.Empty())
        {
            children.Clear();
        }
        children.DeepCopy(source.children, deep_copy);
        offsets = null;
        stepcount = source.stepcount;
        if (stepcount > 0)
        {
            steps = ResizeSteps(steps, step_mem());
            Array.Copy(source.steps, steps, step_mem());
            if (source.offsets != null)
            {
                offsets = new EdgeOffset[stepcount];
                Array.Copy(source.offsets, offsets, stepcount);
            }
        }
        return this;
    }

    // coutln.h: C_OUTLINE::deep_copy.
    internal static C_OUTLINE deep_copy(C_OUTLINE src)
    {
        C_OUTLINE outline = new C_OUTLINE();
        outline.operator_assign(src);
        return outline;
    }

    // coutln.cpp: C_OUTLINE::chain_step.
    internal static ICOORD chain_step(int chaindir)
    {
        return step_coords[chaindir % 4];
    }

    // coutln.cpp: C_OUTLINE::increment_step.
    // Helper for ComputeBinaryOffsets. Increments pos, dir_counts, pos_totals by the step,
    // increment, and vertical step ? x : y position * increment at step s Mod stepcount.
    private void increment_step(int s, int increment, ref ICOORD pos, int[] dir_counts, int[] pos_totals)
    {
        int step_index = Helpers.Modulo(s, stepcount);
        int dir_index = chain_code(step_index);
        dir_counts[dir_index] += increment;
        ICOORD step_vec = step(step_index);
        if (step_vec.x() == 0)
        {
            pos_totals[dir_index] += pos.x() * increment;
        }
        else
        {
            pos_totals[dir_index] += pos.y() * increment;
        }
        pos += step_vec;
    }

    // coutln.h: C_OUTLINE::step_mem.
    private int step_mem()
    {
        return (stepcount + 3) / 4;
    }

    // std::vector<uint8_t>::resize: keeps the prefix, new bytes are zero.
    private static byte[] ResizeSteps(byte[] current, int size)
    {
        if (current.Length == size)
        {
            return current;
        }
        byte[] result = new byte[size];
        Array.Copy(current, result, Math.Min(current.Length, size));
        return result;
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("C_OUTLINE: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
