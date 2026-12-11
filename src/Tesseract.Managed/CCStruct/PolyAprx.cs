// Port of the polygonal approximation of Tesseract 5.5.5 src/ccstruct/blobs.cpp ("Code for
// polygonal approximation from old edgeprog"): cutline, edgesteps_to_edgepts, fix2, poly2,
// ApproximateOutline and ApproximateOutlineList. In 5.5.5 there is no polyaprx.cpp; this code is
// part of blobs.cpp and is called by TBLOB::PolygonalCopy.
//
// Not ported, and why:
// - The poly_debug parameter and its tprintf output: debug printing only, no result depends on it.
// - The poly_wide_objects_better parameter is a constant (true, its default): no upstream config
//   changes it.
//
// Notes on fidelity:
// - Upstream converts the outline into an array of EDGEPTs (stack buffer of 256 entries, or a heap
//   array when the path is longer) and links them with pointers into that array. The
//   port uses an array of EDGEPT objects the same way. Entries that are never written keep their
//   default values, as upstream. The pointer edgepts[-1] that upstream stores as the prev link of
//   the first point is overwritten before it is read and is null here.
// - sum1 and sum2 of fix2 are uint8_t upstream (auto of runlength): they wrap at 256 here too.
// - The tail pointer of ApproximateOutlineList is replaced by a list that is linked afterwards.

using System.Collections.Generic;
using Tesseract.CCUtil;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;

namespace Tesseract.CCStruct;

/// <summary>The temporary EDGEPT array of ApproximateOutline (upstream: a stack buffer or a heap
/// array per outline). The array and its EDGEPT objects are kept between outlines and reset before
/// each use, so that a word does not allocate them again for every outline. Not shared between
/// threads: one is made per word conversion.</summary>
internal sealed class EdgeptScratch
{
    private EDGEPT[] points = new EDGEPT[0];

    /// <summary>Returns at least <paramref name="length"/> EDGEPTs in their default state (as the
    /// EDGEPTs of a newly made array).</summary>
    internal EDGEPT[] Acquire(int length)
    {
        if (points.Length < length)
        {
            EDGEPT[] bigger = new EDGEPT[length];
            for (int i = 0; i < points.Length; ++i)
            {
                bigger[i] = points[i];
            }
            for (int i = points.Length; i < length; ++i)
            {
                bigger[i] = new EDGEPT();
            }
            points = bigger;
        }
        for (int i = 0; i < length; ++i)
        {
            points[i].Reset();
        }
        return points;
    }
}

/// <summary>The polygonal approximation of outlines (blobs.cpp).</summary>
internal static class PolyAprx
{
    // blobs.cpp: poly_wide_objects_better (BOOL_VAR, default true): More accurate approx on wide
    // things.
    private static readonly bool poly_wide_objects_better = true;

    // blobs.cpp: fixed_dist and approx_dist (really int_variables).
    private const int fixed_dist = 20;
    private const int approx_dist = 15;

    // blobs.cpp: par1 and par2.
    private const int par1 = 4500 / (approx_dist * approx_dist);
    private const int par2 = 6750 / (approx_dist * approx_dist);

    // blobs.cpp: cutline. cutline(first,last,area) straightens out a line by partitioning
    // and joining the ends by a straight line.
    internal static void cutline(  // recursive refine
        EDGEPT first,             // ends of line
        EDGEPT last, int area)    // area of object
    {
        EDGEPT edge;       // current edge
        TPOINT vecsum;     // vector sum
        int vlen;          // approx length of vecsum
        TPOINT vec;        // accumulated vector
        EDGEPT maxpoint;   // worst point
        // The squared deviations and their sum need 64 bits (upstream fix after 5.5.5, 1350d38e).
        long maxperp;      // max deviation
        long perp;         // perp distance
        int ptcount;       // no of points
        long squaresum;    // sum of perps

        edge = first; // start of line
        if (edge.next == last)
        {
            return; // simple line
        }

        // vector sum
        vecsum = default;
        vecsum.x = unchecked((short)(last.pos.x - edge.pos.x));
        vecsum.y = unchecked((short)(last.pos.y - edge.pos.y));
        if (vecsum.x == 0 && vecsum.y == 0)
        {
            // special case
            vecsum.x = unchecked((short)-edge.prev!.vec.x);
            vecsum.y = unchecked((short)-edge.prev.vec.y);
        }
        // absolute value
        vlen = vecsum.x > 0 ? vecsum.x : -vecsum.x;
        if (vecsum.y > vlen)
        {
            vlen = vecsum.y; // maximum
        }
        else if (-vecsum.y > vlen)
        {
            vlen = -vecsum.y; // absolute value
        }

        vec = default;
        vec.x = edge.vec.x; // accumulated vector
        vec.y = edge.vec.y;
        maxperp = 0; // none yet
        squaresum = ptcount = 0;
        edge = edge.next!; // move to actual point
        maxpoint = edge;   // in case there isn't one
        do
        {
            perp = vec.cross(vecsum); // get perp distance
            if (perp != 0)
            {
                perp *= perp; // squared deviation
            }
            squaresum += perp; // sum squares
            ptcount++;         // count points
            if (perp > maxperp)
            {
                maxperp = perp;
                maxpoint = edge; // find greatest deviation
            }
            vec.x = unchecked((short)(vec.x + edge.vec.x)); // accumulate vectors
            vec.y = unchecked((short)(vec.y + edge.vec.y));
            edge = edge.next!;
        }
        while (edge != last); // test all line

        perp = vecsum.length2();
        if (perp == 0)
        {
            throw new TessErrorException("cutline: ASSERT_HOST(perp != 0) failed.");
        }

        if (maxperp < 256 * short.MaxValue)
        {
            maxperp <<= 8;
            maxperp /= perp; // true max perp
        }
        else
        {
            maxperp /= perp;
            maxperp <<= 8; // avoid overflow
        }
        if (squaresum < 256 * short.MaxValue)
        {
            // mean squared perp
            perp = (squaresum << 8) / (perp * ptcount);
        }
        else
        {
            // avoid overflow
            perp = ((squaresum / perp) << 8) / ptcount;
        }

        long limit = 10 * (long)area;
        if (maxperp * par1 >= limit || perp * par2 >= limit || vlen >= 126)
        {
            maxpoint.@fixed = true;
            // partitions
            cutline(first, maxpoint, area);
            cutline(maxpoint, last, area);
        }
    }

    // blobs.cpp: edgesteps_to_edgepts. Convert a C_OUTLINE to EDGEPTs.
    private static EDGEPT edgesteps_to_edgepts(  // convert outline
        C_OUTLINE c_outline,                     // input
        EDGEPT[] edgepts)                        // output is array
    {
        int length;        // steps in path
        ICOORD pos;        // current coords
        int stepindex;     // current step
        int stepinc;       // increment
        int epindex;       // current EDGEPT
        ICOORD vec;        // for this 8 step
        ICOORD prev_vec;
        sbyte epdir;       // of this step
        DIR128 prevdir;    // previous dir
        DIR128 dir;        // of this step

        pos = c_outline.start_pos(); // start of loop
        length = c_outline.pathlength();
        stepindex = 0;
        epindex = 0;
        prevdir = new DIR128(-1);
        prev_vec = default;
        // repeated steps
        uint count = 0;
        int prev_stepindex = 0;
        do
        {
            dir = c_outline.step_dir(stepindex);
            vec = c_outline.step(stepindex);
            if (stepindex < length - 1 &&
                c_outline.step_dir(stepindex + 1) - dir == -32)
            {
                dir = new DIR128(unchecked((short)(dir.dir + (128 - 16))));
                vec += c_outline.step(stepindex + 1);
                stepinc = 2;
            }
            else
            {
                stepinc = 1;
            }
            if (count == 0)
            {
                prevdir = dir;
                prev_vec = vec;
            }
            if (prevdir.get_dir() != dir.get_dir())
            {
                edgepts[epindex].pos.x = pos.x();
                edgepts[epindex].pos.y = pos.y();
                prev_vec = prev_vec * unchecked((short)count);
                edgepts[epindex].vec.x = prev_vec.x();
                edgepts[epindex].vec.y = prev_vec.y();
                pos += prev_vec;
                edgepts[epindex].runlength = unchecked((byte)count);
                edgepts[epindex].prev = epindex > 0 ? edgepts[epindex - 1] : null;
                // TODO: reset is_hidden, too?
                edgepts[epindex].@fixed = false;
                edgepts[epindex].next = edgepts[epindex + 1];
                prevdir = new DIR128(unchecked((short)(prevdir.dir + 64)));
                epdir = unchecked((sbyte)(new DIR128(0) - prevdir));
                epdir = unchecked((sbyte)(epdir >> 4));
                epdir = unchecked((sbyte)(epdir & 7));
                edgepts[epindex].dir = epdir;
                edgepts[epindex].src_outline = c_outline;
                edgepts[epindex].start_step = prev_stepindex;
                edgepts[epindex].step_count = stepindex - prev_stepindex;
                epindex++;
                prevdir = dir;
                prev_vec = vec;
                count = 1;
                prev_stepindex = stepindex;
            }
            else
            {
                count++;
            }
            stepindex += stepinc;
        }
        while (stepindex < length);
        edgepts[epindex].pos.x = pos.x();
        edgepts[epindex].pos.y = pos.y();
        prev_vec = prev_vec * unchecked((short)count);
        edgepts[epindex].vec.x = prev_vec.x();
        edgepts[epindex].vec.y = prev_vec.y();
        pos += prev_vec;
        edgepts[epindex].runlength = unchecked((byte)count);
        // TODO: reset is_hidden, too?
        edgepts[epindex].@fixed = false;
        edgepts[epindex].src_outline = c_outline;
        edgepts[epindex].start_step = prev_stepindex;
        edgepts[epindex].step_count = stepindex - prev_stepindex;
        edgepts[epindex].prev = epindex > 0 ? edgepts[epindex - 1] : null;
        edgepts[epindex].next = edgepts[0];
        prevdir = new DIR128(unchecked((short)(prevdir.dir + 64)));
        epdir = unchecked((sbyte)(new DIR128(0) - prevdir));
        epdir = unchecked((sbyte)(epdir >> 4));
        epdir = unchecked((sbyte)(epdir & 7));
        edgepts[epindex].dir = epdir;
        edgepts[0].prev = edgepts[epindex];
        if (!(pos.x() == c_outline.start_pos().x() && pos.y() == c_outline.start_pos().y()))
        {
            throw new TessErrorException("edgesteps_to_edgepts: ASSERT_HOST(pos == start_pos) failed.");
        }
        return edgepts[0];
    }

    // blobs.cpp: fix2. fix2(start,area) fixes points on the outline according to a trial method.
    private static void fix2(  // polygonal approx
        EDGEPT start,          // loop to approximate
        int area)
    {
        EDGEPT edgept;      // current point
        EDGEPT edgept1;
        EDGEPT loopstart;   // modified start of loop
        EDGEPT linestart;   // start of line segment
        int fixed_count;    // no of fixed points
        sbyte dir;
        int d01, d12, d23, gapmin;
        TPOINT d01vec = default, d12vec = default, d23vec = default;
        EDGEPT edgefix, startfix;
        EDGEPT edgefix0, edgefix1, edgefix2, edgefix3;

        edgept = start; // start of loop
        while (((edgept.dir - edgept.prev!.dir + 1) & 7) < 3 &&
               (dir = unchecked((sbyte)((edgept.prev.dir - edgept.next!.dir) & 7))) != 2 && dir != 6)
        {
            edgept = edgept.next; // find suitable start
        }
        loopstart = edgept; // remember start

        // completed flag
        bool stopped = false;
        edgept.@fixed = true; // fix it
        do
        {
            linestart = edgept;      // possible start of line
            sbyte dir1 = edgept.dir; // first direction
            // length of dir1
            byte sum1 = edgept.runlength;
            edgept = edgept.next!;
            sbyte dir2 = edgept.dir; // 2nd direction
            // length in dir2
            byte sum2 = edgept.runlength;
            if (((dir1 - dir2 + 1) & 7) < 3)
            {
                while (edgept.prev!.dir == edgept.next!.dir)
                {
                    edgept = edgept.next; // look at next
                    if (edgept.dir == dir1)
                    {
                        // sum lengths
                        sum1 = unchecked((byte)(sum1 + edgept.runlength));
                    }
                    else
                    {
                        sum2 = unchecked((byte)(sum2 + edgept.runlength));
                    }
                }

                if (edgept == loopstart)
                {
                    // finished
                    stopped = true;
                }
                if (sum2 + sum1 > 2 && linestart.prev!.dir == dir2 &&
                    (linestart.prev.runlength > linestart.runlength || sum2 > sum1))
                {
                    // start is back one
                    linestart = linestart.prev;
                    linestart.@fixed = true;
                }

                if (((edgept.next!.dir - edgept.dir + 1) & 7) >= 3 ||
                    (edgept.dir == dir1 && sum1 >= sum2) ||
                    ((edgept.prev.runlength < edgept.runlength ||
                      (edgept.dir == dir2 && sum2 >= sum1)) &&
                     linestart.next != edgept))
                {
                    edgept = edgept.next;
                }
            }
            // sharp bend
            edgept.@fixed = true;
        }
        // do whole loop
        while (edgept != loopstart && !stopped);

        edgept = start;
        do
        {
            if (((edgept.runlength >= 8) && (edgept.dir != 2) &&
                 (edgept.dir != 6)) ||
                ((edgept.runlength >= 8) &&
                 ((edgept.dir == 2) || (edgept.dir == 6))))
            {
                edgept.@fixed = true;
                edgept1 = edgept.next!;
                edgept1.@fixed = true;
            }
            edgept = edgept.next!;
        }
        while (edgept != start);

        edgept = start;
        do
        {
            // single fixed step
            if (edgept.@fixed &&
                edgept.runlength == 1
                // and neighbours free
                && edgept.next!.@fixed &&
                !edgept.prev!.@fixed
                // same pair of dirs
                && !edgept.next.next!.@fixed &&
                edgept.prev.dir == edgept.next.dir &&
                edgept.prev.prev!.dir == edgept.next.next.dir &&
                ((edgept.prev.dir - edgept.dir + 1) & 7) < 3)
            {
                // unfix it
                edgept.@fixed = false;
                edgept.next.@fixed = false;
            }
            edgept = edgept.next!;   // do all points
        }
        while (edgept != start); // until finished

        stopped = false;
        if (area < 450)
        {
            area = 450;
        }

        // The product needs 64 bits for outlines larger than 2317 pixels (upstream fix after
        // 5.5.5, eb309eef).
        gapmin = (int)((long)area * fixed_dist * fixed_dist / 44000);

        edgept = start;
        fixed_count = 0;
        do
        {
            if (edgept.@fixed)
            {
                fixed_count++;
            }
            edgept = edgept.next!;
        }
        while (edgept != start);
        while (!edgept.@fixed)
        {
            edgept = edgept.next!;
        }
        edgefix0 = edgept;

        edgept = edgept.next!;
        while (!edgept.@fixed)
        {
            edgept = edgept.next!;
        }
        edgefix1 = edgept;

        edgept = edgept.next!;
        while (!edgept.@fixed)
        {
            edgept = edgept.next!;
        }
        edgefix2 = edgept;

        edgept = edgept.next!;
        while (!edgept.@fixed)
        {
            edgept = edgept.next!;
        }
        edgefix3 = edgept;

        startfix = edgefix2;

        do
        {
            if (fixed_count <= 3)
            {
                break; // already too few
            }
            d12vec.diff(edgefix1.pos, edgefix2.pos);
            d12 = d12vec.length2();
            // TODO(rays) investigate this change:
            // Only unfix a point if it is part of a low-curvature section
            // of outline and the total angle change of the outlines is
            // less than 90 degrees, ie the scalar product is positive.
            // if (d12 <= gapmin && edgefix0->vec.dot(edgefix2->vec) > 0) {
            if (d12 <= gapmin)
            {
                d01vec.diff(edgefix0.pos, edgefix1.pos);
                d01 = d01vec.length2();
                d23vec.diff(edgefix2.pos, edgefix3.pos);
                d23 = d23vec.length2();
                if (d01 > d23)
                {
                    edgefix2.@fixed = false;
                    fixed_count--;
                }
                else
                {
                    edgefix1.@fixed = false;
                    fixed_count--;
                    edgefix1 = edgefix2;
                }
            }
            else
            {
                edgefix0 = edgefix1;
                edgefix1 = edgefix2;
            }
            edgefix2 = edgefix3;
            edgept = edgept.next!;
            while (!edgept.@fixed)
            {
                if (edgept == startfix)
                {
                    stopped = true;
                }
                edgept = edgept.next!;
            }
            edgefix3 = edgept;
            edgefix = edgefix2;
        }
        while ((edgefix != startfix) && (!stopped));
    }

    // blobs.cpp: poly2. poly2(startpt,area,path) applies a second approximation to the outline
    // using the points which have been fixed by the first approximation.
    private static EDGEPT poly2(  // second poly
        EDGEPT startpt,           // start of loop
        int area)                 // area of blob box
    {
        EDGEPT edgept;      // current outline point
        EDGEPT? loopstart;  // starting point
        EDGEPT linestart;   // start of line
        int edgesum;        // correction count

        if (area < 1200)
        {
            area = 1200; // minimum value
        }

        loopstart = null; // not found it yet
        edgept = startpt; // start of loop

        do
        {
            // current point fixed and next not
            if (edgept.@fixed && !edgept.next!.@fixed)
            {
                loopstart = edgept; // start of repoly
                break;
            }
            edgept = edgept.next!;     // next point
        }
        while (edgept != startpt); // until found or finished

        if (loopstart == null && !startpt.@fixed)
        {
            // fixed start of loop
            startpt.@fixed = true;
            loopstart = startpt; // or start of loop
        }
        if (loopstart != null)
        {
            do
            {
                edgept = loopstart; // first to do
                do
                {
                    linestart = edgept;
                    edgesum = 0; // sum of lengths
                    do
                    {
                        // sum lengths
                        edgesum += edgept.runlength;
                        edgept = edgept.next!; // move on
                    }
                    while (!edgept.@fixed && edgept != loopstart && edgesum < 126);
                    // reapproximate
                    cutline(linestart, edgept, area);

                    while (edgept.next!.@fixed && edgept != loopstart)
                    {
                        edgept = edgept.next; // look for next non-fixed
                    }
                }
                // do all the loop
                while (edgept != loopstart);
                edgesum = 0;
                do
                {
                    if (edgept.@fixed)
                    {
                        edgesum++;
                    }
                    edgept = edgept.next!;
                }
                // count fixed pts
                while (edgept != loopstart);
                if (edgesum < 3)
                {
                    area /= 2; // must have 3 pts
                }
            }
            while (edgesum < 3);
            do
            {
                linestart = edgept;
                do
                {
                    edgept = edgept.next!;
                }
                while (!edgept.@fixed);
                linestart.next = edgept;
                edgept.prev = linestart;
                linestart.vec.x = unchecked((short)(edgept.pos.x - linestart.pos.x));
                linestart.vec.y = unchecked((short)(edgept.pos.y - linestart.pos.y));
            }
            while (edgept != loopstart);
        }
        else
        {
            edgept = startpt; // start of loop
        }

        loopstart = edgept; // new start
        return loopstart;   // correct exit
    }

    // blobs.cpp: ApproximateOutline (tesspoly_outline). Approximate an outline from chain codes
    // form using the old tess algorithm.
    // If allow_detailed_fx is true, the EDGEPTs in the returned TBLOB
    // contain pointers to the input C_OUTLINEs that enable higher-resolution
    // feature extraction that does not use the polygonal approximation.
    private static TESSLINE ApproximateOutline(bool allow_detailed_fx, C_OUTLINE c_outline,
                                               EdgeptScratch scratch)
    {
        // Converted path. Upstream uses a stack buffer of FASTEDGELENGTH entries, or a heap array
        // with one entry per step for a longer path. A polygon has at most one point per step and
        // upstream only forms the address of the entry after the last point, so pathlength + 2
        // entries are enough here and give the same result.
        EDGEPT[] edgepts = scratch.Acquire(c_outline.pathlength() + 2);

        // bounding box
        TBOX loop_box = c_outline.bounding_box();
        int area = loop_box.height();
        if (!poly_wide_objects_better && loop_box.width() > area)
        {
            area = loop_box.width();
        }
        area *= area;
        edgesteps_to_edgepts(c_outline, edgepts);
        fix2(edgepts[0], area);
        EDGEPT edgept = poly2(edgepts[0], area); // 2nd approximation.
        EDGEPT startpt = edgept;
        EDGEPT? result = null;
        EDGEPT? prev_result = null;
        do
        {
            EDGEPT new_pt = new EDGEPT();
            new_pt.pos = edgept.pos;
            new_pt.prev = prev_result;
            if (prev_result == null)
            {
                result = new_pt;
            }
            else
            {
                prev_result.next = new_pt;
                new_pt.prev = prev_result;
            }
            if (allow_detailed_fx)
            {
                new_pt.src_outline = edgept.src_outline;
                new_pt.start_step = edgept.start_step;
                new_pt.step_count = edgept.step_count;
            }
            prev_result = new_pt;
            edgept = edgept.next!;
        }
        while (edgept != startpt);
        prev_result.next = result;
        result!.prev = prev_result;
        return TESSLINE.BuildFromOutlineList(result);
    }

    // blobs.cpp: ApproximateOutlineList. Iterate the given list of outlines, converting to TESSLINE
    // by polygonal approximation and recursively any children. The TESSLINEs are appended to
    // tessline_list in the order upstream links them through its tail pointer.
    internal static void ApproximateOutlineList(bool allow_detailed_fx, C_OUTLINE_LIST outlines,
                                                bool children, List<TESSLINE> tessline_list,
                                                EdgeptScratch? scratch = null)
    {
        scratch ??= new EdgeptScratch();
        C_OUTLINE_IT ol_it = new C_OUTLINE_IT(outlines);
        for (ol_it.MarkCyclePt(); !ol_it.CycledList(); ol_it.Forward())
        {
            C_OUTLINE outline = ol_it.Data();
            if (outline.pathlength() > 0)
            {
                TESSLINE tessline = ApproximateOutline(allow_detailed_fx, outline, scratch);
                tessline.is_hole = children;
                tessline_list.Add(tessline);
            }
            if (!outline.child().Empty())
            {
                ApproximateOutlineList(allow_detailed_fx, outline.child(), true, tessline_list, scratch);
            }
        }
    }
}
