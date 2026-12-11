// Port of Tesseract 5.5.5 src/textord/pithsync.h and pithsync.cpp (tag 5.5.5, 4292f689).
//
// FPCUTPT (a cut point of the dynamic program), check_pitch_sync2 and check_pitch_sync3 (the fast
// fixed pitch cell search).
//
// Not ported: the tprintf output of upstream (the "Impossible sqsum" message and the dump
// that is switched on by textord_test_x and textord_test_y).
//
// Notes on fidelity: int16_t is short with an explicit cast at every narrowing, uint32_t is uint
// (the shifts and the masks are computed unchecked), the cut points are an array of objects that
// starts zeroed like the value-initialized std::vector<FPCUTPT> upstream. The globals
// textord_balance_factor and textord_fast_pitch_test (topitch.cpp) are read from the registry of
// the engine.

using System;
using System.Numerics;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using FPSEGPT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>.Iterator;
using FPSEGPT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>;

namespace Tesseract.Textord;

/// <summary>A cut point of the fixed pitch dynamic program (pithsync.h: FPCUTPT).</summary>
internal sealed class FPCUTPT
{
    internal bool faked;         // faked split point
    internal bool terminal;      // successful end
    internal short fake_count;   // total fakes to here

    private short region_index;  // cut serial number
    private short mid_cuts;      // no of cheap cuts
    private int xpos;            // location
    private uint back_balance;   // proj backwards
    private uint fwd_balance;    // proj forwards
    private FPCUTPT? pred;       // optimal previous
    private double mean_sum;     // mean so far
    private double sq_sum;       // summed distsances
    private double cost;         // cost function

    // Puts every field back to zero, like an element of a value-initialized std::vector<FPCUTPT>
    // (for reuse of the object).
    internal void Reset()
    {
        faked = false;
        terminal = false;
        fake_count = 0;
        region_index = 0;
        mid_cuts = 0;
        xpos = 0;
        back_balance = 0;
        fwd_balance = 0;
        pred = null;
        mean_sum = 0;
        sq_sum = 0;
        cost = 0;
    }

    // pithsync.h: FPCUTPT::position.
    internal int position()
    {
        return xpos;
    }

    // pithsync.h: FPCUTPT::cost_function.
    internal double cost_function()
    {
        return cost;
    }

    // pithsync.h: FPCUTPT::squares.
    internal double squares()
    {
        return sq_sum;
    }

    // pithsync.h: FPCUTPT::sum.
    internal double sum()
    {
        return mean_sum;
    }

    // pithsync.h: FPCUTPT::previous.
    internal FPCUTPT? previous()
    {
        return pred;
    }

    // pithsync.h: FPCUTPT::cheap_cuts.
    internal short cheap_cuts()
    {
        return mid_cuts;
    }

    // pithsync.h: FPCUTPT::index.
    internal short index()
    {
        return region_index;
    }

    // pithsync.cpp: FPCUTPT::setup.
    // Constructor to make a new FPCUTPT.
    internal void setup(FPCUTPT[] cutpts,    // predecessors
                        int array_origin,    // start coord
                        STATS projection,    // vertical occupation
                        short zero_count,    // official zero
                        short pitch,         // proposed pitch
                        int x,               // position
                        short offset)        // dist to gap
    {
        // half of pitch
        short half_pitch = (short)(pitch / 2 - 1);
        uint lead_flag; // new flag
        int ind;        // current position

        if (half_pitch > 31)
        {
            half_pitch = 31;
        }
        else if (half_pitch < 0)
        {
            half_pitch = 0;
        }
        lead_flag = unchecked((uint)(1 << half_pitch));

        pred = null;
        mean_sum = 0;
        sq_sum = offset * offset;
        cost = sq_sum;
        faked = false;
        terminal = false;
        fake_count = 0;
        xpos = x;
        region_index = 0;
        mid_cuts = 0;
        if (x == array_origin)
        {
            back_balance = 0;
            fwd_balance = 0;
            for (ind = 0; ind <= half_pitch; ind++)
            {
                fwd_balance >>= 1;
                if (projection.pile_count(ind) > zero_count)
                {
                    fwd_balance |= lead_flag;
                }
            }
        }
        else
        {
            unchecked
            {
                back_balance = cutpts[x - 1 - array_origin].back_balance << 1;
                back_balance &= lead_flag + (lead_flag - 1);
            }
            if (projection.pile_count(x) > zero_count)
            {
                back_balance |= 1;
            }
            fwd_balance = cutpts[x - 1 - array_origin].fwd_balance >> 1;
            if (projection.pile_count(x + half_pitch) > zero_count)
            {
                fwd_balance |= lead_flag;
            }
        }
    }

    // pithsync.cpp: FPCUTPT::assign.
    // Evaluate a cut point against all the predecessors in range.
    internal void assign(PithSync owner,        // the parameters of topitch.cpp
                         FPCUTPT[] cutpts,      // predecessors
                         int array_origin,      // start coord
                         int x,                 // position
                         bool faking,           // faking this one
                         bool mid_cut,          // cheap cut.
                         short offset,          // dist to gap
                         STATS projection,      // vertical occupation
                         float projection_scale, // scaling
                         short zero_count,      // official zero
                         short pitch,           // proposed pitch
                         short pitch_error)     // allowed tolerance
    {
        int index;              // test index
        short balance_count;    // ding factor
        short r_index;          // test cut number
        FPCUTPT segpt;          // segment point
        int dist;               // from prev segment
        double sq_dist;         // squared distance
        double mean;            // mean pitch
        double total;           // total dists
        double factor;          // cost function
        // half of pitch
        short half_pitch = (short)(pitch / 2 - 1);
        uint lead_flag;         // new flag

        if (half_pitch > 31)
        {
            half_pitch = 31;
        }
        else if (half_pitch < 0)
        {
            half_pitch = 0;
        }
        lead_flag = unchecked((uint)(1 << half_pitch));

        unchecked
        {
            back_balance = cutpts[x - 1 - array_origin].back_balance << 1;
            back_balance &= lead_flag + (lead_flag - 1);
        }
        if (projection.pile_count(x) > zero_count)
        {
            back_balance |= 1;
        }
        fwd_balance = cutpts[x - 1 - array_origin].fwd_balance >> 1;
        if (projection.pile_count(x + half_pitch) > zero_count)
        {
            fwd_balance |= lead_flag;
        }

        // The parameters do not change during the call: read them once, not per predecessor.
        double balance_factor = owner.textord_balance_factor.Value;
        bool fast_pitch_test = owner.textord_fast_pitch_test.Value;

        xpos = x;
        cost = float.MaxValue;
        pred = null;
        faked = faking;
        terminal = false;
        region_index = 0;
        fake_count = short.MaxValue;
        for (index = x - pitch - pitch_error; index <= x - pitch + pitch_error; index++)
        {
            if (index >= array_origin)
            {
                segpt = cutpts[index - array_origin];
                dist = x - segpt.xpos;
                if (!segpt.terminal && segpt.fake_count < short.MaxValue)
                {
                    balance_count = 0;
                    if (balance_factor > 0)
                    {
                        if (fast_pitch_test)
                        {
                            lead_flag = back_balance ^ segpt.fwd_balance;
                            balance_count = 0;
                            while (lead_flag != 0)
                            {
                                balance_count++;
                                lead_flag &= unchecked(lead_flag - 1);
                            }
                        }
                        else
                        {
                            // Upstream:
                            //   for (balance_index = 0; index + balance_index < x - balance_index; balance_index++)
                            //     balance_count += (projection.pile_count(index + balance_index) <= zero_count) ^
                            //                      (projection.pile_count(x - balance_index) <= zero_count);
                            // The sum is the number of differing bits of two runs of the occupancy table.
                            balance_count = (short)(balance_count +
                                owner.CountDifferences(index - array_origin, x - array_origin));
                        }
                        balance_count =
                            (short)(balance_count * balance_factor / projection_scale);
                    }
                    r_index = (short)(segpt.region_index + 1);
                    total = segpt.mean_sum + dist;
                    balance_count += offset;
                    sq_dist = dist * dist + segpt.sq_sum + balance_count * balance_count;
                    mean = total / r_index;
                    factor = mean - pitch;
                    factor *= factor;
                    factor += sq_dist / (r_index) - mean * mean;
                    if (factor < cost && segpt.fake_count + (faked ? 1 : 0) <= fake_count)
                    {
                        cost = factor; // find least cost
                        pred = segpt;  // save path
                        mean_sum = total;
                        sq_sum = sq_dist;
                        fake_count = (short)(segpt.fake_count + (faked ? 1 : 0));
                        mid_cuts = (short)(segpt.mid_cuts + (mid_cut ? 1 : 0));
                        region_index = r_index;
                    }
                }
            }
        }
    }

    // pithsync.cpp: FPCUTPT::assign_cheap.
    // Evaluate a cut point against the one predecessor a pitch away.
    internal void assign_cheap(PithSync owner,        // the parameters of topitch.cpp
                               FPCUTPT[] cutpts,      // predecessors
                               int array_origin,      // start coord
                               int x,                 // position
                               bool faking,           // faking this one
                               bool mid_cut,          // cheap cut.
                               short offset,          // dist to gap
                               STATS projection,      // vertical occupation
                               float projection_scale, // scaling
                               short zero_count,      // official zero
                               short pitch)           // proposed pitch
    {
        int index;              // test index
        short balance_count;    // ding factor
        short r_index;          // test cut number
        FPCUTPT segpt;          // segment point
        int dist;               // from prev segment
        double sq_dist;         // squared distance
        double mean;            // mean pitch
        double total;           // total dists
        double factor;          // cost function
        // half of pitch
        short half_pitch = (short)(pitch / 2 - 1);
        uint lead_flag;         // new flag

        if (half_pitch > 31)
        {
            half_pitch = 31;
        }
        else if (half_pitch < 0)
        {
            half_pitch = 0;
        }
        lead_flag = unchecked((uint)(1 << half_pitch));

        unchecked
        {
            back_balance = cutpts[x - 1 - array_origin].back_balance << 1;
            back_balance &= lead_flag + (lead_flag - 1);
        }
        if (projection.pile_count(x) > zero_count)
        {
            back_balance |= 1;
        }
        fwd_balance = cutpts[x - 1 - array_origin].fwd_balance >> 1;
        if (projection.pile_count(x + half_pitch) > zero_count)
        {
            fwd_balance |= lead_flag;
        }

        xpos = x;
        cost = float.MaxValue;
        pred = null;
        faked = faking;
        terminal = false;
        region_index = 0;
        fake_count = short.MaxValue;
        index = x - pitch;
        if (index >= array_origin)
        {
            segpt = cutpts[index - array_origin];
            dist = x - segpt.xpos;
            if (!segpt.terminal && segpt.fake_count < short.MaxValue)
            {
                balance_count = 0;
                if (owner.textord_balance_factor.Value > 0)
                {
                    lead_flag = back_balance ^ segpt.fwd_balance;
                    balance_count = 0;
                    while (lead_flag != 0)
                    {
                        balance_count++;
                        lead_flag &= unchecked(lead_flag - 1);
                    }
                    balance_count =
                        (short)(balance_count * owner.textord_balance_factor.Value / projection_scale);
                }
                r_index = (short)(segpt.region_index + 1);
                total = segpt.mean_sum + dist;
                balance_count += offset;
                sq_dist = dist * dist + segpt.sq_sum + balance_count * balance_count;
                mean = total / r_index;
                factor = mean - pitch;
                factor *= factor;
                factor += sq_dist / (r_index) - mean * mean;
                cost = factor; // find least cost
                pred = segpt;  // save path
                mean_sum = total;
                sq_sum = sq_dist;
                fake_count = (short)(segpt.fake_count + (faked ? 1 : 0));
                mid_cuts = (short)(segpt.mid_cuts + (mid_cut ? 1 : 0));
                region_index = r_index;
            }
        }
    }
}

/// <summary>The fast fixed pitch cell search (pithsync.cpp).</summary>
internal sealed class PithSync
{
    internal readonly BoolParam textord_fast_pitch_test;
    internal readonly DoubleParam textord_balance_factor;
    private readonly IntParam pitsync_linear_version;
    private readonly DoubleParam pitsync_joined_edge;

    // The parameters that pithsync.cpp reads: textord_balance_factor and textord_fast_pitch_test
    // are declared in topitch.cpp, pitsync_linear_version and pitsync_joined_edge in pitsync1.cpp.
    internal PithSync(ParamsVectors globalParams)
    {
        textord_fast_pitch_test = ParamsLookup.FindBool(globalParams, "textord_fast_pitch_test");
        textord_balance_factor = ParamsLookup.FindDouble(globalParams, "textord_balance_factor");
        pitsync_linear_version = ParamsLookup.FindInt(globalParams, "pitsync_linear_version");
        pitsync_joined_edge = ParamsLookup.FindDouble(globalParams, "pitsync_joined_edge");
    }

    // pithsync.cpp: check_pitch_sync2.
    // Construct the lattice of possible segmentation points and choose the
    // optimal path. Return the optimal path only.
    // The return value is a measure of goodness of the sync.
    internal double check_pitch_sync2(BLOBNBOX_IT blob_it,    // blobs to do
                                      short blob_count,       // no of blobs
                                      short pitch,            // pitch estimate
                                      short pitch_error,      // tolerance
                                      STATS projection,       // vertical
                                      int projection_left,    // edges //scale factor
                                      int projection_right,
                                      float projection_scale,
                                      out short occupation_count, // no of occupied cells
                                      FPSEGPT_LIST seg_list,  // output list
                                      short start,            // start of good range
                                      short end)              // end of good range
    {
        bool faking;                 // illegal cut pt
        bool mid_cut;                // cheap cut pt.
        int x;                       // current coord
        short blob_index;            // blob number
        int left_edge;               // of word
        int right_edge;              // of word
        int array_origin;            // x coord of array
        short offset;                // dist to legal area
        short zero_count;            // projection zero
        int best_left_x = 0;         // for equals
        int best_right_x = 0;        // right edge
        TBOX this_box;               // bounding box
        TBOX next_box;               // box of next blob
        FPSEGPT segpt;               // segment point
        double mean_sum;             // computes result
        short best_fake;             // best fake level
        short best_count;            // no of cuts
        BLOBNBOX_IT this_it;         // copy iterator
        FPSEGPT_IT seg_it = new FPSEGPT_IT(seg_list); // output iterator

        zero_count = 0;
        if (pitch < 3)
        {
            pitch = 3; // nothing ludicrous
        }
        if ((pitch - 3) / 2 < pitch_error)
        {
            pitch_error = (short)((pitch - 3) / 2);
        }
        this_it = new BLOBNBOX_IT(blob_it);
        this_box = BlobBoxFunctions.box_next(this_it); // get box
        for (left_edge = projection_left;
             projection.pile_count(left_edge) == 0 && left_edge < projection_right; left_edge++)
        {
        }
        for (right_edge = projection_right;
             projection.pile_count(right_edge) == 0 && right_edge > left_edge; right_edge--)
        {
        }
        if (!(right_edge >= left_edge))
        {
            throw new TessErrorException("check_pitch_sync2: ASSERT_HOST(right_edge >= left_edge) failed.");
        }
        if (pitsync_linear_version.Value >= 4)
        {
            return check_pitch_sync3(projection_left, projection_right, zero_count, pitch, pitch_error,
                                     projection, projection_scale, out occupation_count, seg_list, start, end);
        }
        array_origin = left_edge - pitch;
        // array of points
        FPCUTPT[] cutpts = NewCutPoints(right_edge - left_edge + pitch * 2 + 1);
        FillUnoccupied(projection, zero_count, array_origin, right_edge - left_edge + pitch * 2 + 1);
        for (x = array_origin; x < left_edge; x++)
        {
            // free cuts
            cutpts[x - array_origin].setup(cutpts, array_origin, projection, zero_count, pitch, x, 0);
        }
        for (offset = 0; offset <= pitch_error; offset++, x++)
        {
            // not quite free
            cutpts[x - array_origin].setup(cutpts, array_origin, projection, zero_count, pitch, x, offset);
        }

        this_it = new BLOBNBOX_IT(blob_it);
        this_box = BlobBoxFunctions.box_next(this_it); // first box
        next_box = BlobBoxFunctions.box_next(this_it); // second box
        blob_index = 1;
        while (x < right_edge - pitch_error)
        {
            if (x > this_box.right() + pitch_error && blob_index < blob_count)
            {
                this_box = next_box;
                next_box = BlobBoxFunctions.box_next(this_it);
                blob_index++;
            }
            faking = false;
            mid_cut = false;
            if (x <= this_box.left())
            {
                offset = 0;
            }
            else if (x <= this_box.left() + pitch_error)
            {
                offset = (short)(x - this_box.left());
            }
            else if (x >= this_box.right())
            {
                offset = 0;
            }
            else if (x >= next_box.left() && blob_index < blob_count)
            {
                offset = (short)(x - next_box.left());
                if (this_box.right() - x < offset)
                {
                    offset = (short)(this_box.right() - x);
                }
            }
            else if (x >= this_box.right() - pitch_error)
            {
                offset = (short)(this_box.right() - x);
            }
            else if (x - this_box.left() > pitch * pitsync_joined_edge.Value &&
                     this_box.right() - x > pitch * pitsync_joined_edge.Value)
            {
                mid_cut = true;
                offset = 0;
            }
            else
            {
                faking = true;
                offset = (short)projection.pile_count(x);
            }
            cutpts[x - array_origin].assign(this, cutpts, array_origin, x, faking, mid_cut, offset,
                                            projection, projection_scale, zero_count, pitch, pitch_error);
            x++;
        }

        best_fake = short.MaxValue;
        // best path
        double best_cost = int.MaxValue;
        best_count = short.MaxValue;
        while (x < right_edge + pitch)
        {
            offset = (short)(x < right_edge ? right_edge - x : 0);
            cutpts[x - array_origin].assign(this, cutpts, array_origin, x, false, false, offset, projection,
                                            projection_scale, zero_count, pitch, pitch_error);
            cutpts[x - array_origin].terminal = true;
            if (cutpts[x - array_origin].index() + cutpts[x - array_origin].fake_count <=
                best_count + best_fake)
            {
                if (cutpts[x - array_origin].fake_count < best_fake ||
                    (cutpts[x - array_origin].fake_count == best_fake &&
                     cutpts[x - array_origin].cost_function() < best_cost))
                {
                    best_fake = cutpts[x - array_origin].fake_count;
                    best_cost = cutpts[x - array_origin].cost_function();
                    best_left_x = x;
                    best_right_x = x;
                    best_count = cutpts[x - array_origin].index();
                }
                else if (cutpts[x - array_origin].fake_count == best_fake && x == best_right_x + 1 &&
                         cutpts[x - array_origin].cost_function() == best_cost)
                {
                    // exactly equal
                    best_right_x = x;
                }
            }
            x++;
        }
        if (!(best_fake < short.MaxValue))
        {
            throw new TessErrorException("check_pitch_sync2: ASSERT_HOST(best_fake < INT16_MAX) failed.");
        }

        // end of best path
        FPCUTPT? best_end = cutpts[(best_left_x + best_right_x) / 2 - array_origin];
        occupation_count = -1;
        do
        {
            for (x = best_end!.position() - pitch + pitch_error;
                 x < best_end.position() - pitch_error && projection.pile_count(x) == 0; x++)
            {
            }
            if (x < best_end.position() - pitch_error)
            {
                occupation_count++;
            }
            // copy it
            segpt = new FPSEGPT(best_end);
            seg_it.AddBeforeThenMove(segpt);
            best_end = best_end.previous();
        }
        while (best_end != null);
        seg_it.MoveToLast();
        mean_sum = seg_it.Data().sum();
        mean_sum = mean_sum * mean_sum / best_count;
        return seg_it.Data().squares() - mean_sum;
    }

    // pithsync.cpp: check_pitch_sync3.
    // Construct the lattice of possible segmentation points and choose the
    // optimal path. Return the optimal path only.
    // The return value is a measure of goodness of the sync.
    internal double check_pitch_sync3(int projection_left,    // edges //to be considered 0
                                      int projection_right,
                                      short zero_count,
                                      short pitch,            // pitch estimate
                                      short pitch_error,      // tolerance
                                      STATS projection,       // vertical
                                      float projection_scale, // scale factor
                                      out short occupation_count, // no of occupied cells
                                      FPSEGPT_LIST seg_list,  // output list
                                      short start,            // start of good range
                                      short end)              // end of good range
    {
        bool faking;                 // illegal cut pt
        bool mid_cut;                // cheap cut pt.
        int left_edge;               // of word
        int right_edge;              // of word
        int x;                       // current coord
        int array_origin;            // x coord of array
        int offset;                  // dist to legal area
        short projection_offset;     // from scaled projection
        int prev_zero;               // previous zero dist
        int next_zero;               // next zero dist
        short zero_offset;           // scan window
        int best_left_x = 0;         // for equals
        int best_right_x = 0;        // right edge
        FPSEGPT segpt;               // segment point
        int minindex;                // next input position
        int test_index;              // index to mins
        double mean_sum;             // computes result
        short best_fake;             // best fake level
        short best_count;            // no of cuts
        FPSEGPT_IT seg_it = new FPSEGPT_IT(seg_list); // output iterator

        end = (short)((end - start) % pitch);
        if (pitch < 3)
        {
            pitch = 3; // nothing ludicrous
        }
        if ((pitch - 3) / 2 < pitch_error)
        {
            pitch_error = (short)((pitch - 3) / 2);
        }
        // min dist of zero
        zero_offset = (short)(pitch * pitsync_joined_edge.Value);
        for (left_edge = projection_left;
             projection.pile_count(left_edge) == 0 && left_edge < projection_right; left_edge++)
        {
        }
        for (right_edge = projection_right;
             projection.pile_count(right_edge) == 0 && right_edge > left_edge; right_edge--)
        {
        }
        array_origin = left_edge - pitch;
        // array of points
        FPCUTPT[] cutpts = NewCutPoints(right_edge - left_edge + pitch * 2 + 1);
        FillUnoccupied(projection, zero_count, array_origin, right_edge - left_edge + pitch * 2 + 1);
        // local min results
        bool[] mins = new bool[pitch_error * 2 + 1];
        for (x = array_origin; x < left_edge; x++)
        {
            // free cuts
            cutpts[x - array_origin].setup(cutpts, array_origin, projection, zero_count, pitch, x, 0);
        }
        prev_zero = left_edge - 1;
        for (offset = 0; offset <= pitch_error; offset++, x++)
        {
            // not quite free
            cutpts[x - array_origin].setup(cutpts, array_origin, projection, zero_count, pitch, x,
                                           (short)offset);
        }

        for (offset = -pitch_error, minindex = 0; offset < pitch_error; offset++, minindex++)
        {
            mins[minindex] = projection.local_min(x + offset);
        }
        next_zero = x + zero_offset + 1;
        for (offset = next_zero - 1; offset >= x; offset--)
        {
            if (projection.pile_count(offset) <= zero_count)
            {
                next_zero = offset;
                break;
            }
        }
        while (x < right_edge - pitch_error)
        {
            mins[minindex] = projection.local_min(x + pitch_error);
            minindex++;
            if (minindex > pitch_error * 2)
            {
                minindex = 0;
            }
            faking = false;
            mid_cut = false;
            offset = 0;
            if (projection.pile_count(x) <= zero_count)
            {
                prev_zero = x;
            }
            else
            {
                for (offset = 1; offset <= pitch_error; offset++)
                {
                    if (projection.pile_count(x + offset) <= zero_count ||
                        projection.pile_count(x - offset) <= zero_count)
                    {
                        break;
                    }
                }
            }
            if (offset > pitch_error)
            {
                if (x - prev_zero > zero_offset && next_zero - x > zero_offset)
                {
                    for (offset = 0; offset <= pitch_error; offset++)
                    {
                        test_index = minindex + pitch_error + offset;
                        if (test_index > pitch_error * 2)
                        {
                            test_index -= pitch_error * 2 + 1;
                        }
                        if (mins[test_index])
                        {
                            break;
                        }
                        test_index = minindex + pitch_error - offset;
                        if (test_index > pitch_error * 2)
                        {
                            test_index -= pitch_error * 2 + 1;
                        }
                        if (mins[test_index])
                        {
                            break;
                        }
                    }
                }
                if (offset > pitch_error)
                {
                    offset = projection.pile_count(x);
                    faking = true;
                }
                else
                {
                    projection_offset = (short)(projection.pile_count(x) / projection_scale);
                    if (projection_offset > offset)
                    {
                        offset = projection_offset;
                    }
                    mid_cut = true;
                }
            }
            if ((start == 0 && end == 0) || !textord_fast_pitch_test.Value ||
                (x - projection_left - start) % pitch <= end)
            {
                cutpts[x - array_origin].assign(this, cutpts, array_origin, x, faking, mid_cut, (short)offset,
                                                projection, projection_scale, zero_count, pitch, pitch_error);
            }
            else
            {
                cutpts[x - array_origin].assign_cheap(this, cutpts, array_origin, x, faking, mid_cut,
                                                      (short)offset, projection, projection_scale, zero_count, pitch);
            }
            x++;
            if (next_zero < x || next_zero == x + zero_offset)
            {
                next_zero = x + zero_offset + 1;
            }
            if (projection.pile_count(x + zero_offset) <= zero_count)
            {
                next_zero = x + zero_offset;
            }
        }

        best_fake = short.MaxValue;
        // best path
        double best_cost = int.MaxValue;
        best_count = short.MaxValue;
        while (x < right_edge + pitch)
        {
            offset = x < right_edge ? right_edge - x : 0;
            cutpts[x - array_origin].assign(this, cutpts, array_origin, x, false, false, (short)offset, projection,
                                            projection_scale, zero_count, pitch, pitch_error);
            cutpts[x - array_origin].terminal = true;
            if (cutpts[x - array_origin].index() + cutpts[x - array_origin].fake_count <=
                best_count + best_fake)
            {
                if (cutpts[x - array_origin].fake_count < best_fake ||
                    (cutpts[x - array_origin].fake_count == best_fake &&
                     cutpts[x - array_origin].cost_function() < best_cost))
                {
                    best_fake = cutpts[x - array_origin].fake_count;
                    best_cost = cutpts[x - array_origin].cost_function();
                    best_left_x = x;
                    best_right_x = x;
                    best_count = cutpts[x - array_origin].index();
                }
                else if (cutpts[x - array_origin].fake_count == best_fake && x == best_right_x + 1 &&
                         cutpts[x - array_origin].cost_function() == best_cost)
                {
                    // exactly equal
                    best_right_x = x;
                }
            }
            x++;
        }
        if (!(best_fake < short.MaxValue))
        {
            throw new TessErrorException("check_pitch_sync3: ASSERT_HOST(best_fake < INT16_MAX) failed.");
        }

        // end of best path
        FPCUTPT? best_end = cutpts[(best_left_x + best_right_x) / 2 - array_origin];
        occupation_count = -1;
        do
        {
            for (x = best_end!.position() - pitch + pitch_error;
                 x < best_end.position() - pitch_error && projection.pile_count(x) == 0; x++)
            {
            }
            if (x < best_end.position() - pitch_error)
            {
                occupation_count++;
            }
            // copy it
            segpt = new FPSEGPT(best_end);
            seg_it.AddBeforeThenMove(segpt);
            best_end = best_end.previous();
        }
        while (best_end != null);
        seg_it.MoveToLast();
        mean_sum = seg_it.Data().sum();
        mean_sum = mean_sum * mean_sum / best_count;
        return seg_it.Data().squares() - mean_sum;
    }

    // The cut points of the current check_pitch_sync2 or check_pitch_sync3 call. The array and its
    // objects are kept between calls (one PithSync per engine, and the calls do not nest).
    private FPCUTPT[] cutpts_scratch = new FPCUTPT[0];

    // The occupancy table of the current call: the test (projection.pile_count(array_origin + i) <= zero_count),
    // that FPCUTPT.assign repeats in its balance loop, computed once per position i. Bit i of unoccupied_fwd is
    // the test for position i, bit j of unoccupied_rev is the test for position unoccupied_count - 1 - j, so
    // that a run of positions in either direction is a run of bits in increasing order.
    private ulong[] unoccupied_fwd = new ulong[0];
    private ulong[] unoccupied_rev = new ulong[0];
    private int unoccupied_count;

    // Fills the table for the positions array_origin .. array_origin + count - 1, the range of the cut points.
    private void FillUnoccupied(STATS projection, short zero_count, int array_origin, int count)
    {
        int words = (count >> 6) + 2; // one spare word: BitsAt may read the word after the last bit
        if (unoccupied_fwd.Length < words)
        {
            unoccupied_fwd = new ulong[words];
            unoccupied_rev = new ulong[words];
        }
        Array.Clear(unoccupied_fwd, 0, words);
        Array.Clear(unoccupied_rev, 0, words);
        unoccupied_count = count;
        for (int i = 0; i < count; i++)
        {
            if (projection.pile_count(array_origin + i) <= zero_count)
            {
                unoccupied_fwd[i >> 6] |= 1UL << (i & 63);
                int j = count - 1 - i;
                unoccupied_rev[j >> 6] |= 1UL << (j & 63);
            }
        }
    }

    // The 64 bits of bits that start at the bit position pos (the bit pos is the lowest bit of the result).
    private static ulong BitsAt(ulong[] bits, int pos)
    {
        int word = pos >> 6;
        int shift = pos & 63;
        ulong low = bits[word] >> shift;
        return shift == 0 ? low : low | (bits[word + 1] << (64 - shift));
    }

    // The balance loop of FPCUTPT::assign: the number of balance_index >= 0 with
    // index + balance_index < x - balance_index for which the occupancy tests of the positions
    // index + balance_index and x - balance_index differ. index and x are table positions
    // (position - array_origin).
    internal int CountDifferences(int index, int x)
    {
        int remaining = (x - index + 1) / 2; // the number of balance_index values
        int forward = index;
        int backward = unoccupied_count - 1 - x;
        int differences = 0;
        while (remaining > 0)
        {
            ulong different = BitsAt(unoccupied_fwd, forward) ^ BitsAt(unoccupied_rev, backward);
            if (remaining < 64)
            {
                different &= (1UL << remaining) - 1;
                differences += BitOperations.PopCount(different);
                break;
            }
            differences += BitOperations.PopCount(different);
            forward += 64;
            backward += 64;
            remaining -= 64;
        }
        return differences;
    }

    // std::vector<FPCUTPT> cutpts(n): value-initialized, every member is zero.
    private FPCUTPT[] NewCutPoints(int count)
    {
        if (cutpts_scratch.Length < count)
        {
            FPCUTPT[] bigger = new FPCUTPT[count];
            for (int i = 0; i < cutpts_scratch.Length; i++)
            {
                bigger[i] = cutpts_scratch[i];
            }
            for (int i = cutpts_scratch.Length; i < count; i++)
            {
                bigger[i] = new FPCUTPT();
            }
            cutpts_scratch = bigger;
        }
        for (int i = 0; i < count; i++)
        {
            cutpts_scratch[i].Reset();
        }
        return cutpts_scratch;
    }
}
