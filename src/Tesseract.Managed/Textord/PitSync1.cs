// Port of Tesseract 5.5.5 src/textord/pitsync1.h and pitsync1.cpp (tag 5.5.5, 4292f689).
//
// FPSEGPT, check_pitch_sync (the old lattice version of the fixed pitch cell search) and
// make_illegal_segment. The lattice is a ConsList of ELISTs like upstream (FPSEGPT_LIST_CLIST of
// FPSEGPT_LIST), so the order of the points and the iterator states are the same.
//
// Not ported: the commented-out debug code of upstream and the tprintf calls (the "Impossible
// sqsum" message, the "made fake" line written to stderr).
//
// Notes on fidelity: int16_t members and locals are short here and every narrowing from int is an
// explicit cast, like the implicit conversion in C++. Types of the expressions follow C++.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using FPSEGPT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>.Iterator;
using FPSEGPT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>;
using FPSEGPT_LIST_C_IT = Tesseract.CCUtil.ConsList<Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>>.Iterator;
using FPSEGPT_LIST_CLIST = Tesseract.CCUtil.ConsList<Tesseract.CCUtil.IntrusiveForwardList<Tesseract.Textord.FPSEGPT>>;

namespace Tesseract.Textord;

/// <summary>A point of the segmentation lattice (pitsync1.h: FPSEGPT).</summary>
internal sealed class FPSEGPT : IntrusiveForwardList<FPSEGPT>.Link
{
    internal bool faked;         // faked split point
    internal bool terminal;      // successful end
    internal short fake_count;   // total fakes to here

    private short mid_cuts;      // no of cheap cuts
    private int xpos;            // location
    private FPSEGPT? pred;       // optimal previous
    private double mean_sum;     // mean so far
    private double sq_sum;       // summed distsances
    private double cost;         // cost function

    // pitsync1.h: FPSEGPT::FPSEGPT() = default.
    internal FPSEGPT()
    {
    }

    // pitsync1.cpp: FPSEGPT::FPSEGPT(FPCUTPT *).
    // The existing FPCUTPT is duplicated.
    internal FPSEGPT(FPCUTPT cutpt) // create from new form
    {
        pred = null;
        mean_sum = cutpt.sum();
        sq_sum = cutpt.squares();
        cost = cutpt.cost_function();
        faked = cutpt.faked;
        terminal = cutpt.terminal;
        fake_count = cutpt.fake_count;
        xpos = cutpt.position();
        mid_cuts = cutpt.cheap_cuts();
    }

    // pitsync1.cpp: FPSEGPT::FPSEGPT(int32_t).
    internal FPSEGPT(int x) // position
    {
        xpos = x;
        pred = null;
        mean_sum = 0;
        sq_sum = 0;
        cost = 0;
        faked = false;
        terminal = false;
        fake_count = 0;
        mid_cuts = 0;
    }

    // pitsync1.cpp: FPSEGPT::FPSEGPT(int32_t, bool, int16_t, int16_t, int16_t, int16_t, FPSEGPT_LIST *).
    internal FPSEGPT(int x,                // position
                     bool faking,          // faking this one
                     short offset,         // dist to gap
                     short region_index,   // segment number
                     short pitch,          // proposed pitch
                     short pitch_error,    // allowed tolerance
                     FPSEGPT_LIST prev_list) // previous segment
    {
        fake_count = 0;
        xpos = x;
        mean_sum = 0.0;
        sq_sum = 0.0;
        short best_fake;               // on previous
        FPSEGPT segpt;                 // segment point
        int dist;                      // from prev segment
        double sq_dist;                // squared distance
        double mean;                   // mean pitch
        double total;                  // total dists
        double factor;                 // cost function
        FPSEGPT_IT pred_it = new FPSEGPT_IT(prev_list); // for previous segment

        cost = float.MaxValue;
        pred = null;
        faked = faking;
        terminal = false;
        best_fake = short.MaxValue;
        mid_cuts = 0;
        for (pred_it.MarkCyclePt(); !pred_it.CycledList(); pred_it.Forward())
        {
            segpt = pred_it.Data();
            if (segpt.fake_count < best_fake)
            {
                best_fake = segpt.fake_count;
            }
            dist = x - segpt.xpos;
            if (dist >= pitch - pitch_error && dist <= pitch + pitch_error && !segpt.terminal)
            {
                total = segpt.mean_sum + dist;
                sq_dist = dist * dist + segpt.sq_sum + offset * offset;
                // sum of squarees
                mean = total / region_index;
                factor = mean - pitch;
                factor *= factor;
                factor += sq_dist / (region_index) - mean * mean;
                if (factor < cost)
                {
                    cost = factor; // find least cost
                    pred = segpt;  // save path
                    mean_sum = total;
                    sq_sum = sq_dist;
                    fake_count = (short)(segpt.fake_count + (faked ? 1 : 0));
                }
            }
        }
        if (fake_count > best_fake + 1)
        {
            pred = null; // fail it
        }
    }

    // pitsync1.h: FPSEGPT::position.
    internal int position()
    {
        return xpos;
    }

    // pitsync1.h: FPSEGPT::cost_function.
    internal double cost_function()
    {
        return cost;
    }

    // pitsync1.h: FPSEGPT::squares.
    internal double squares()
    {
        return sq_sum;
    }

    // pitsync1.h: FPSEGPT::sum.
    internal double sum()
    {
        return mean_sum;
    }

    // pitsync1.h: FPSEGPT::previous.
    internal FPSEGPT? previous()
    {
        return pred;
    }

    // pitsync1.h: FPSEGPT::cheap_cuts.
    internal short cheap_cuts()
    {
        return mid_cuts;
    }
}

/// <summary>The old fixed pitch cell search (pitsync1.cpp).</summary>
internal sealed class PitSync1
{
    private readonly DoubleParam pitsync_joined_edge;

    // pitsync1.cpp: INT_VAR(pitsync_linear_version), double_VAR(pitsync_joined_edge) and
    // double_VAR(pitsync_offset_freecut_fraction) live in the registry of the engine. Only
    // pitsync_joined_edge is read here.
    internal PitSync1(ParamsVectors globalParams)
    {
        pitsync_joined_edge = ParamsLookup.FindDouble(globalParams, "pitsync_joined_edge");
    }

    // pitsync1.cpp: check_pitch_sync.
    // Construct the lattice of possible segmentation points and choose the
    // optimal path. Return the optimal path only.
    // The return value is a measure of goodness of the sync.
    internal double check_pitch_sync(BLOBNBOX_IT blob_it,  // blobs to do
                                     short blob_count,     // no of blobs
                                     short pitch,          // pitch estimate
                                     short pitch_error,    // tolerance
                                     STATS projection,     // vertical
                                     FPSEGPT_LIST seg_list) // output list
    {
        int x;                       // current coord
        short min_index;             // blob number
        short max_index;             // blob number
        int left_edge;               // of word
        int right_edge;              // of word
        int right_max;               // max allowed x
        int min_x;                   // in this region
        int max_x;
        short region_index;
        short best_region_index = 0; // for best result
        short offset;                // dist to legal area
        int left_best_x;             // edge of good region
        int right_best_x;            // right edge
        TBOX min_box;                // bounding box
        TBOX max_box;                // bounding box
        TBOX next_box;               // box of next blob
        FPSEGPT segpt;               // segment point
        FPSEGPT_LIST segpts;         // points in a segment
        double best_cost;            // best path
        double mean_sum;             // computes result
        FPSEGPT? best_end;           // end of best path
        BLOBNBOX_IT min_it;          // copy iterator
        BLOBNBOX_IT max_it;          // copy iterator
        FPSEGPT_IT segpt_it = new FPSEGPT_IT();          // iterator
        // output segments
        FPSEGPT_IT outseg_it = new FPSEGPT_IT(seg_list);
        FPSEGPT_LIST_CLIST lattice = new FPSEGPT_LIST_CLIST(); // list of lists
        // region iterator
        FPSEGPT_LIST_C_IT lattice_it = new FPSEGPT_LIST_C_IT(lattice);

        if (pitch < 3)
        {
            pitch = 3; // nothing ludicrous
        }
        if ((pitch - 3) / 2 < pitch_error)
        {
            pitch_error = (short)((pitch - 3) / 2);
        }
        min_it = new BLOBNBOX_IT(blob_it);
        min_box = BlobBoxFunctions.box_next(min_it); // get box
        // left of word
        left_edge = min_box.left() + pitch_error;
        for (min_index = 1; min_index < blob_count; min_index++)
        {
            min_box = BlobBoxFunctions.box_next(min_it);
        }
        right_edge = min_box.right(); // end of word
        max_x = left_edge;
        // min permissible
        min_x = max_x - pitch + pitch_error * 2 + 1;
        right_max = right_edge + pitch - pitch_error - 1;
        segpts = new FPSEGPT_LIST(); // list of points
        segpt_it.SetToList(segpts);
        for (x = min_x; x <= max_x; x++)
        {
            segpt = new FPSEGPT(x); // make a new one
                                    // put in list
            segpt_it.AddAfterThenMove(segpt);
        }
        // first segment
        lattice_it.AddBeforeThenMove(segpts);
        min_index = 0;
        region_index = 1;
        best_cost = float.MaxValue;
        best_end = null;
        min_it = new BLOBNBOX_IT(blob_it);
        min_box = BlobBoxFunctions.box_next(min_it); // first box
        do
        {
            left_best_x = -1;
            right_best_x = -1;
            segpts = new FPSEGPT_LIST(); // list of points
            segpt_it.SetToList(segpts);
            min_x += pitch - pitch_error; // next limits
            max_x += pitch + pitch_error;
            while (min_box.right() < min_x && min_index < blob_count)
            {
                min_index++;
                min_box = BlobBoxFunctions.box_next(min_it);
            }
            max_it = new BLOBNBOX_IT(min_it);
            max_index = min_index;
            max_box = min_box;
            next_box = BlobBoxFunctions.box_next(max_it);
            for (x = min_x; x <= max_x && x <= right_max; x++)
            {
                while (x < right_edge && max_index < blob_count && x > max_box.right())
                {
                    max_index++;
                    max_box = next_box;
                    next_box = BlobBoxFunctions.box_next(max_it);
                }
                if (x <= max_box.left() + pitch_error || x >= max_box.right() - pitch_error ||
                    x >= right_edge || (max_index < blob_count - 1 && x >= next_box.left()) ||
                    (x - max_box.left() > pitch * pitsync_joined_edge.Value &&
                     max_box.right() - x > pitch * pitsync_joined_edge.Value))
                {
                    if (x - max_box.left() > 0 && x - max_box.left() <= pitch_error)
                    {
                        // dist to real break
                        offset = (short)(x - max_box.left());
                    }
                    else if (max_box.right() - x > 0 && max_box.right() - x <= pitch_error &&
                             (max_index >= blob_count - 1 || x < next_box.left()))
                    {
                        offset = (short)(max_box.right() - x);
                    }
                    else
                    {
                        offset = 0;
                    }
                    segpt = new FPSEGPT(x, false, offset, region_index, pitch, pitch_error, lattice_it.Data());
                }
                else
                {
                    offset = (short)projection.pile_count(x);
                    segpt = new FPSEGPT(x, true, offset, region_index, pitch, pitch_error, lattice_it.Data());
                }
                if (segpt.previous() != null)
                {
                    segpt_it.AddAfterThenMove(segpt);
                    if (x >= right_edge - pitch_error)
                    {
                        segpt.terminal = true; // no more wanted
                        if (segpt.cost_function() < best_cost)
                        {
                            best_cost = segpt.cost_function();
                            // find least
                            best_end = segpt;
                            best_region_index = region_index;
                            left_best_x = x;
                            right_best_x = x;
                        }
                        else if (segpt.cost_function() == best_cost && right_best_x == x - 1)
                        {
                            right_best_x = x;
                        }
                    }
                }
                // else: delete segpt, no good
            }
            if (segpts.Empty())
            {
                if (best_end != null)
                {
                    break; // already found one
                }
                make_illegal_segment(lattice_it.Data(), min_box, min_it, region_index, pitch,
                                     pitch_error, segpts);
            }
            else
            {
                if (right_best_x > left_best_x + 1)
                {
                    left_best_x = (left_best_x + right_best_x + 1) / 2;
                    for (segpt_it.MarkCyclePt();
                         !segpt_it.CycledList() && segpt_it.Data().position() != left_best_x;
                         segpt_it.Forward())
                    {
                    }
                    if (segpt_it.Data().position() == left_best_x)
                    {
                        // middle of region
                        best_end = segpt_it.Data();
                    }
                }
            }
            // new segment
            lattice_it.AddBeforeThenMove(segpts);
            region_index++;
        }
        while (min_x < right_edge);
        if (best_end == null)
        {
            // ASSERT_HOST(best_end != nullptr); must always find some
            throw new TessErrorException("check_pitch_sync: ASSERT_HOST(best_end != nullptr) failed.");
        }

        for (lattice_it.MarkCyclePt(); !lattice_it.CycledList(); lattice_it.Forward())
        {
            segpts = lattice_it.Data();
            segpt_it.SetToList(segpts);
            for (segpt_it.MarkCyclePt(); !segpt_it.CycledList() && segpt_it.Data() != best_end;
                 segpt_it.Forward())
            {
            }
            if (segpt_it.Data() == best_end)
            {
                // save good one
                segpt = segpt_it.Extract()!;
                outseg_it.AddBeforeThenMove(segpt);
                best_end = segpt.previous();
            }
        }
        if (best_end != null)
        {
            throw new TessErrorException("check_pitch_sync: ASSERT_HOST(best_end == nullptr) failed.");
        }
        if (outseg_it.Empty())
        {
            throw new TessErrorException("check_pitch_sync: ASSERT_HOST(!outseg_it.empty()) failed.");
        }
        outseg_it.MoveToLast();
        mean_sum = outseg_it.Data().sum();
        mean_sum = mean_sum * mean_sum / best_region_index;
        lattice.DeepClear(); // shift the lot
        return outseg_it.Data().squares() - mean_sum;
    }

    // pitsync1.cpp: make_illegal_segment.
    // Make a fake set of chop points due to having no legal places.
    internal static void make_illegal_segment(FPSEGPT_LIST prev_list, // previous segments
                                              TBOX blob_box,          // bounding box
                                              BLOBNBOX_IT blob_it,    // iterator
                                              short region_index,     // number of segment
                                              short pitch,            // pitch estimate
                                              short pitch_error,      // tolerance
                                              FPSEGPT_LIST seg_list)  // output list
    {
        int x;           // current coord
        int min_x = 0;   // in this region
        int max_x = 0;
        short offset;    // dist to edge
        FPSEGPT segpt;   // segment point
        FPSEGPT prevpt;  // previous point
        float best_cost; // best path
        FPSEGPT_IT segpt_it = new FPSEGPT_IT(seg_list); // iterator
        // previous points
        FPSEGPT_IT prevpt_it = new FPSEGPT_IT(prev_list);
        // The iterator is passed by value upstream: the caller keeps its own position.
        blob_it = new BLOBNBOX_IT(blob_it);

        best_cost = float.MaxValue;
        for (prevpt_it.MarkCyclePt(); !prevpt_it.CycledList(); prevpt_it.Forward())
        {
            prevpt = prevpt_it.Data();
            if (prevpt.cost_function() < best_cost)
            {
                // find least
                best_cost = (float)prevpt.cost_function();
                min_x = prevpt.position();
                max_x = min_x; // limits on coords
            }
            else if (prevpt.cost_function() == best_cost)
            {
                max_x = prevpt.position();
            }
        }
        min_x += pitch - pitch_error;
        max_x += pitch + pitch_error;
        for (x = min_x; x <= max_x; x++)
        {
            while (x > blob_box.right())
            {
                blob_box = BlobBoxFunctions.box_next(blob_it);
            }
            offset = (short)(x - blob_box.left());
            if (blob_box.right() - x < offset)
            {
                offset = (short)(blob_box.right() - x);
            }
            segpt = new FPSEGPT(x, false, offset, region_index, pitch, pitch_error, prev_list);
            if (segpt.previous() != null)
            {
                if (offset < 0)
                {
                    throw new TessErrorException("make_illegal_segment: ASSERT_HOST(offset >= 0) failed.");
                }
                // make one up
                segpt_it.AddAfterThenMove(segpt);
                segpt.faked = true;
                segpt.fake_count++;
            }
            // else: delete segpt
        }
    }
}
