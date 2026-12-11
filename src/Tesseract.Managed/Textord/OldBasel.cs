// Port of Tesseract 5.5.5 src/textord/oldbasel.h and src/textord/oldbasel.cpp: the old baseline
// algorithm. Textord.make_old_baselines fits a baseline spline to every row of a block, corrects the
// x-heights and ascender and descender heights of the rows against each other and against the block
// (correlate_lines), and the free functions of oldbasel.cpp are members of the class OldBasel, which
// holds the parameters of the file.
//
// Not ported, and why:
// - Debug output: the tprintf calls of textord_oldbl_debug and textord_debug_baselines, the
//   blob_it.set_to_list call that only feeds the debug message of make_old_baselines, and the
//   ScrollView plot of textord_show_final_rows in find_textlines (compiled out with GRAPHICS_DISABLED).
//   None of them changes a result. textord_oldbl_debug and textord_debug_baselines stay registered in
//   the parameter catalog and are not read.
// - make_height_array: declared in oldbasel.h, never defined in oldbasel.cpp.
// - The largest x-height that correlate_neighbours computes upstream (variable biggest) is never read.
//
// Notes on fidelity:
// - The file-scope parameters of oldbasel.cpp and the three parameters of makerow.cpp that this file
//   reads (textord_old_xheight, textord_min_xheight, textord_spline_medianwin) are found in the
//   parameter registry by name, and read at each use, as upstream does.
// - compute_row_xheight and compute_block_xheight are members of Textord from makerow.cpp (Makerow.cs).
// - Upstream char partids is a signed char; its values are always 0 to MAXPARTS - 1, so a byte array
//   holds them exactly. find_lesser_parts reads them as unsigned char upstream, the same way here.
// - The float and double expression types follow the C++ code: float arithmetic stays float, a
//   double result is narrowed where upstream assigns it to a float, and int16_t coordinates are
//   promoted to int or float where the other operand asks for it. ABS is the macro of the C++ file.
// - Upstream std::vector arrays are sized by the blob count before get_blob_coords replaces it with
//   the count of real blobs (the outcount reference); the arrays keep the first size, as upstream.

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using TO_ROW_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.TO_ROW>.Iterator;
using CCStructBase = Tesseract.CCStruct.CCStruct;

namespace Tesseract.Textord;

/// <summary>
/// The parameters of oldbasel.cpp, and the free functions of the file (oldbasel.h), which read them.
/// </summary>
internal sealed class OldBasel
{
    // oldbasel.cpp: TURNLIMIT. min size for turning point.
    internal const int TURNLIMIT = 1;

    // oldbasel.cpp: X_HEIGHT_FRACTION. x-height/caps height.
    internal const double X_HEIGHT_FRACTION = 0.7;

    // oldbasel.cpp: DESCENDER_FRACTION. descender/x-height.
    internal const double DESCENDER_FRACTION = 0.5;

    // oldbasel.cpp: MIN_ASC_FRACTION. min size of ascenders.
    internal const double MIN_ASC_FRACTION = 0.20;

    // oldbasel.cpp: MIN_DESC_FRACTION. min size of descenders.
    internal const double MIN_DESC_FRACTION = 0.25;

    // oldbasel.cpp: MINASCRISE. min ascender/desc step.
    internal const double MINASCRISE = 2.0;

    // oldbasel.cpp: MAXHEIGHTVARIANCE. accepted variation in x-height.
    internal const double MAXHEIGHTVARIANCE = 0.15;

    // oldbasel.cpp: MAXHEIGHT. max blob height.
    internal const int MAXHEIGHT = 300;

    // oldbasel.cpp: MAXOVERLAP. max 10% missed overlap.
    internal const double MAXOVERLAP = 0.1;

    // oldbasel.cpp: MAXBADRUN. max non best for failed.
    internal const int MAXBADRUN = 2;

    // oldbasel.cpp: HEIGHTBUCKETS. Num of buckets.
    internal const int HEIGHTBUCKETS = 200;

    // oldbasel.cpp: MODENUM.
    internal const int MODENUM = 10;

    // oldbasel.cpp: MAXPARTS.
    internal const int MAXPARTS = 6;

    // oldbasel.cpp: SPLINESIZE.
    internal const int SPLINESIZE = 23;

    // oldbasel.cpp: kMinModeFactorOcropus.
    internal const int kMinModeFactorOcropus = 32;

    // oldbasel.cpp: kMinModeFactor.
    internal const int kMinModeFactor = 12;

    // oldbasel.cpp: textord_really_old_xheight. Use original wiseowl xheight.
    internal readonly BoolParam textord_really_old_xheight;

    // oldbasel.cpp: textord_oldbl_paradef. Use para default mechanism.
    internal readonly BoolParam textord_oldbl_paradef;

    // oldbasel.cpp: textord_oldbl_split_splines. Split stepped splines.
    internal readonly BoolParam textord_oldbl_split_splines;

    // oldbasel.cpp: textord_oldbl_merge_parts. Merge suspect partitions.
    internal readonly BoolParam textord_oldbl_merge_parts;

    // oldbasel.cpp: oldbl_corrfix. Improve correlation of heights.
    internal readonly BoolParam oldbl_corrfix;

    // oldbasel.cpp: oldbl_xhfix. Fix bug in modes threshold for xheights.
    internal readonly BoolParam oldbl_xhfix;

    // oldbasel.cpp: textord_ocropus_mode. Make baselines for ocropus.
    internal readonly BoolParam textord_ocropus_mode;

    // oldbasel.cpp: oldbl_xhfract. Fraction of est allowed in calc.
    internal readonly DoubleParam oldbl_xhfract;

    // oldbasel.cpp: oldbl_holed_losscount. Max lost before fallback line used.
    internal readonly IntParam oldbl_holed_losscount;

    // oldbasel.cpp: oldbl_dot_error_size. Max aspect ratio of a dot.
    internal readonly DoubleParam oldbl_dot_error_size;

    // oldbasel.cpp: textord_oldbl_jumplimit. X fraction for new partition.
    internal readonly DoubleParam textord_oldbl_jumplimit;

    // makerow.cpp: textord_old_xheight. Use old xheight algorithm.
    internal readonly BoolParam textord_old_xheight;

    // makerow.cpp: textord_min_xheight. Min credible pixel xheight.
    internal readonly IntParam textord_min_xheight;

    // makerow.cpp: textord_spline_medianwin. Size of window for spline segmentation.
    internal readonly IntParam textord_spline_medianwin;

    // oldbasel.cpp: the file-scope parameters, found in the registry of the engine by name.
    internal OldBasel(ParamsVectors globalParams)
    {
        textord_really_old_xheight = ParamsLookup.FindBool(globalParams, "textord_really_old_xheight");
        textord_oldbl_paradef = ParamsLookup.FindBool(globalParams, "textord_oldbl_paradef");
        textord_oldbl_split_splines = ParamsLookup.FindBool(globalParams, "textord_oldbl_split_splines");
        textord_oldbl_merge_parts = ParamsLookup.FindBool(globalParams, "textord_oldbl_merge_parts");
        oldbl_corrfix = ParamsLookup.FindBool(globalParams, "oldbl_corrfix");
        oldbl_xhfix = ParamsLookup.FindBool(globalParams, "oldbl_xhfix");
        textord_ocropus_mode = ParamsLookup.FindBool(globalParams, "textord_ocropus_mode");
        oldbl_xhfract = ParamsLookup.FindDouble(globalParams, "oldbl_xhfract");
        oldbl_holed_losscount = ParamsLookup.FindInt(globalParams, "oldbl_holed_losscount");
        oldbl_dot_error_size = ParamsLookup.FindDouble(globalParams, "oldbl_dot_error_size");
        textord_oldbl_jumplimit = ParamsLookup.FindDouble(globalParams, "textord_oldbl_jumplimit");
        textord_old_xheight = ParamsLookup.FindBool(globalParams, "textord_old_xheight");
        textord_min_xheight = ParamsLookup.FindInt(globalParams, "textord_min_xheight");
        textord_spline_medianwin = ParamsLookup.FindInt(globalParams, "textord_spline_medianwin");
    }

    // oldbasel.cpp: ABS macro. The sign test of the C++ macro, not Math.Abs, so that -0 keeps its sign.
    internal static float ABS(float x)
    {
        return x < 0 ? -x : x;
    }

    // oldbasel.cpp: get_blob_coords. Fill the blobcoords array with the coordinates of the blobs
    // in the row. The return value is the first guess at the line height.
    internal int get_blob_coords(TO_ROW row, int lineheight, TBOX[] blobcoords, ref bool holed_line,
                                 ref int outcount)
    {
        // blobs
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(row.blob_list());
        int blobindex;     // no along text line
        int losscount;     // lost blobs
        int maxlosscount;  // greatest lost blobs
        // height stat collection
        STATS heightstat = new STATS(0, MAXHEIGHT - 1);

        if (blob_it.Empty())
        {
            return 0; // none
        }
        maxlosscount = 0;
        losscount = 0;
        blob_it.MarkCyclePt();
        blobindex = 0;
        do
        {
            blobcoords[blobindex] = BlobBoxFunctions.box_next_pre_chopped(blob_it);
            if (blobcoords[blobindex].height() > lineheight * 0.25)
            {
                heightstat.add(blobcoords[blobindex].height(), 1);
            }
            if (blobindex == 0 || blobcoords[blobindex].height() > lineheight * 0.25 || blob_it.CycledList())
            {
                blobindex++; // no of merged blobs
                losscount = 0;
            }
            else
            {
                if (blobcoords[blobindex].height() < blobcoords[blobindex].width() * oldbl_dot_error_size.Value &&
                    blobcoords[blobindex].width() < blobcoords[blobindex].height() * oldbl_dot_error_size.Value)
                {
                    // counts as dot
                    blobindex++;
                    losscount = 0;
                }
                else
                {
                    losscount++; // lost it
                    if (losscount > maxlosscount)
                    {
                        // remember max
                        maxlosscount = losscount;
                    }
                }
            }
        }
        while (!blob_it.CycledList());

        holed_line = maxlosscount > oldbl_holed_losscount.Value;
        outcount = blobindex; // total blobs

        if (heightstat.get_total() > 1)
        {
            // guess x-height
            return (int)heightstat.ile(0.25);
        }
        else
        {
            return blobcoords[0].height();
        }
    }

    // oldbasel.cpp: make_first_baseline. Make the first estimate at a baseline, either by shifting
    // a supplied previous spline, or by doing a piecewise linear approximation using all the blobs.
    internal void make_first_baseline(TBOX[] blobcoords, int blobcount, int[] xcoords, int[] ycoords,
                                      QSPLINE? spline, QSPLINE baseline, float jumplimit)
    {
        int leftedge;             // left edge of line
        int rightedge;            // right edge of line
        int blobindex;            // current blob
        int segment;              // current segment
        float prevy;
        float thisy;
        float nexty;              // 3 y coords
        float y1;
        float y2;
        float y3;                 // 3 smooth blobs
        float maxmax;
        float minmin;             // absolute limits
        int x2 = 0;               // right edge of old y3
        int ycount;               // no of ycoords in use
        float[] yturns = new float[SPLINESIZE];  // y coords of turn pts
        int[] xturns = new int[SPLINESIZE];      // xcoords of turn pts
        int[] xstarts = new int[SPLINESIZE + 1];
        int segments;             // no of segments
        ICOORD shift;             // shift of spline

        prevy = 0;
        // left edge of row
        leftedge = blobcoords[0].left();
        // right edge of line
        rightedge = blobcoords[blobcount - 1].right();
        if (spline == null                // no given spline
            || spline.segments < 3        // or trivial
                                          // or too non-overlap
            || spline.xcoords![1] > leftedge + MAXOVERLAP * (rightedge - leftedge)
            || spline.xcoords[spline.segments - 1] < rightedge - MAXOVERLAP * (rightedge - leftedge))
        {
            if (textord_oldbl_paradef.Value)
            {
                return; // use default
            }
            xstarts[0] = blobcoords[0].left() - 1;
            for (blobindex = 0; blobindex < blobcount; blobindex++)
            {
                xcoords[blobindex] = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) / 2;
                ycoords[blobindex] = blobcoords[blobindex].bottom();
            }
            xstarts[1] = blobcoords[blobcount - 1].right() + 1;
            segments = 1; // no of segments

            // linear
            baseline.operator_assign(new QSPLINE(xstarts, segments, xcoords, ycoords, blobcount, 1));

            if (blobcount >= 3)
            {
                y1 = y2 = y3 = 0.0f;
                ycount = 0;
                segment = 0; // no of segments
                maxmax = minmin = 0.0f;
                thisy = (float)(ycoords[0] - baseline.y(xcoords[0]));
                nexty = (float)(ycoords[1] - baseline.y(xcoords[1]));
                for (blobindex = 2; blobindex < blobcount; blobindex++)
                {
                    prevy = thisy; // shift ycoords
                    thisy = nexty;
                    nexty = (float)(ycoords[blobindex] - baseline.y(xcoords[blobindex]));
                    // middle of smooth y
                    if (ABS(thisy - prevy) < jumplimit && ABS(thisy - nexty) < jumplimit)
                    {
                        y1 = y2; // shift window
                        y2 = y3;
                        y3 = thisy; // middle point
                        ycount++;
                        // local max
                        if (ycount >= 3 && ((y1 < y2 && y2 >= y3)
                                            // local min
                                            || (y1 > y2 && y2 <= y3)))
                        {
                            if (segment < SPLINESIZE - 2)
                            {
                                // turning pt
                                xturns[segment] = x2;
                                yturns[segment] = y2;
                                segment++; // no of spline segs
                            }
                        }
                        if (ycount == 1)
                        {
                            maxmax = minmin = y3; // initialise limits
                        }
                        else
                        {
                            if (y3 > maxmax)
                            {
                                maxmax = y3; // biggest max
                            }
                            if (y3 < minmin)
                            {
                                minmin = y3; // smallest min
                            }
                        }
                        // possible turning pt
                        x2 = blobcoords[blobindex - 1].right();
                    }
                }

                jumplimit *= 1.2f;
                // must be wavy
                if (maxmax - minmin > jumplimit)
                {
                    ycount = segment; // no of segments
                    for (blobindex = 0, segment = 1; blobindex < ycount; blobindex++)
                    {
                        if (yturns[blobindex] > minmin + jumplimit || yturns[blobindex] < maxmax - jumplimit)
                        {
                            // significant peak
                            if (segment == 1 || yturns[blobindex] > prevy + jumplimit || yturns[blobindex] < prevy - jumplimit)
                            {
                                // different to previous
                                xstarts[segment] = xturns[blobindex];
                                segment++;
                                prevy = yturns[blobindex];
                            }
                            // bigger max
                            else if ((prevy > minmin + jumplimit && yturns[blobindex] > prevy)
                                     // smaller min
                                     || (prevy < maxmax - jumplimit && yturns[blobindex] < prevy))
                            {
                                xstarts[segment - 1] = xturns[blobindex];
                                // improved previous
                                prevy = yturns[blobindex];
                            }
                        }
                    }
                    xstarts[segment] = blobcoords[blobcount - 1].right() + 1;
                    segments = segment; // no of segments
                    // linear
                    baseline.operator_assign(new QSPLINE(xstarts, segments, xcoords, ycoords, blobcount, 1));
                }
            }
        }
        else
        {
            baseline.operator_assign(spline!); // copy it
            shift = new ICOORD(0, unchecked((short)(blobcoords[0].bottom() - spline!.y(blobcoords[0].right()))));
            baseline.move(shift);
        }
    }

    // oldbasel.cpp: make_holed_baseline. Make the first estimate at a baseline for a row with many
    // blobs lost, either by shifting a supplied previous spline, or by fitting a straight line of the
    // given gradient through the blobs.
    internal static void make_holed_baseline(TBOX[] blobcoords, int blobcount, QSPLINE? spline,
                                             QSPLINE baseline, float gradient)
    {
        int leftedge;   // left edge of line
        int rightedge;  // right edge of line
        int blobindex;  // current blob
        float x;        // centre of row
        ICOORD shift;   // shift of spline

        DetLineFit lms = new DetLineFit(); // straight baseline
        int[] xstarts = new int[2];        // straight line
        double[] coeffs = new double[3];
        float c;                           // line parameter

        // left edge of row
        leftedge = blobcoords[0].left();
        // right edge of line
        rightedge = blobcoords[blobcount - 1].right();
        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            lms.Add(new ICOORD(unchecked((short)((blobcoords[blobindex].left() + blobcoords[blobindex].right()) / 2)),
                               blobcoords[blobindex].bottom()));
        }
        lms.ConstrainedFit(gradient, out c);
        xstarts[0] = leftedge;
        xstarts[1] = rightedge;
        coeffs[0] = 0;
        coeffs[1] = gradient;
        coeffs[2] = c;
        baseline.operator_assign(new QSPLINE(1, xstarts, coeffs));
        if (spline != null                 // no given spline
            && spline.segments >= 3        // or trivial
                                           // or too non-overlap
            && spline.xcoords![1] <= leftedge + MAXOVERLAP * (rightedge - leftedge)
            && spline.xcoords![spline.segments - 1] >= rightedge - MAXOVERLAP * (rightedge - leftedge))
        {
            baseline.operator_assign(spline); // copy it
            x = (float)((leftedge + rightedge) / 2.0);
            shift = new ICOORD(0, unchecked((short)(gradient * x + c - spline.y(x))));
            baseline.move(shift);
        }
    }

    // oldbasel.cpp: partition_line. Partition a row of blobs into different groups of continuous
    // y position. jumplimit specifies the max allowable limit on a jump before a new partition is
    // started. The return value is the biggest partition.
    internal int partition_line(TBOX[] blobcoords, int blobcount, ref int numparts, byte[] partids,
                                int[] partsizes, QSPLINE spline, float jumplimit, float[] ydiffs)
    {
        int blobindex;                   // no along text line
        int bestpart;                    // best new partition
        int biggestpart;                 // part with most members
        float diff;                      // difference from line
        int startx;                      // index of start blob
        float[] partdiffs = new float[MAXPARTS];  // step between parts

        for (bestpart = 0; bestpart < MAXPARTS; bestpart++)
        {
            partsizes[bestpart] = 0; // zero them all
        }

        startx = get_ydiffs(blobcoords, blobcount, spline, ydiffs);
        numparts = 1; // 1 partition
        bestpart = -1; // first point
        float drift = 0.0f;
        float last_delta = 0.0f;
        for (blobindex = startx; blobindex < blobcount; blobindex++)
        {
            // do each blob in row
            diff = ydiffs[blobindex]; // diff from line
            bestpart = choose_partition(diff, partdiffs, bestpart, jumplimit, ref drift, ref last_delta, ref numparts);
            // record partition
            partids[blobindex] = (byte)bestpart;
            partsizes[bestpart]++; // another in it
        }

        bestpart = -1; // first point
        drift = 0.0f;
        last_delta = 0.0f;
        partsizes[0]--; // doing 1st pt again
        // do each blob in row
        for (blobindex = startx; blobindex >= 0; blobindex--)
        {
            diff = ydiffs[blobindex]; // diff from line
            bestpart = choose_partition(diff, partdiffs, bestpart, jumplimit, ref drift, ref last_delta, ref numparts);
            // record partition
            partids[blobindex] = (byte)bestpart;
            partsizes[bestpart]++; // another in it
        }

        for (biggestpart = 0, bestpart = 1; bestpart < numparts; bestpart++)
        {
            if (partsizes[bestpart] >= partsizes[biggestpart])
            {
                biggestpart = bestpart; // new biggest
            }
        }
        if (textord_oldbl_merge_parts.Value)
        {
            merge_oldbl_parts(blobcoords, blobcount, partids, partsizes, biggestpart, jumplimit);
        }
        return biggestpart; // biggest partition
    }

    // oldbasel.cpp: merge_oldbl_parts. For any adjacent group of blobs in a different part, put them
    // in the main part if they fit closely to neighbours in the main part.
    internal static void merge_oldbl_parts(TBOX[] blobcoords, int blobcount, byte[] partids, int[] partsizes,
                                           int biggestpart, float jumplimit)
    {
        bool found_one;   // found a bestpart blob
        bool close_one;   // found was close enough
        int blobindex;    // no along text line
        int prevpart;     // previous iteration
        int runlength;    // no in this part
        float diff;       // difference from line
        int startx;       // index of start blob
        int test_blob;    // another index
        FCOORD coord;     // blob coordinate
        float m;
        float c;          // fitted line
        QLSQ stats = new QLSQ(); // line stuff

        prevpart = biggestpart;
        runlength = 0;
        startx = 0;
        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            if (partids[blobindex] != prevpart)
            {
                if (prevpart != biggestpart && runlength > MAXBADRUN)
                {
                    stats.clear();
                    for (test_blob = startx; test_blob < blobindex; test_blob++)
                    {
                        coord = new FCOORD((float)((blobcoords[test_blob].left() + blobcoords[test_blob].right()) / 2.0),
                                           blobcoords[test_blob].bottom());
                        stats.add(coord.x(), coord.y());
                    }
                    stats.fit(1);
                    m = (float)stats.get_b();
                    c = (float)stats.get_c();
                    found_one = false;
                    close_one = false;
                    for (test_blob = 1;
                         !found_one && (startx - test_blob >= 0 || blobindex + test_blob <= blobcount);
                         test_blob++)
                    {
                        if (startx - test_blob >= 0 && partids[startx - test_blob] == biggestpart)
                        {
                            found_one = true;
                            coord = new FCOORD((float)((blobcoords[startx - test_blob].left() + blobcoords[startx - test_blob].right()) / 2.0),
                                               blobcoords[startx - test_blob].bottom());
                            diff = m * coord.x() + c - coord.y();
                            if (diff < jumplimit && -diff < jumplimit)
                            {
                                close_one = true;
                            }
                        }
                        if (blobindex + test_blob <= blobcount && partids[blobindex + test_blob - 1] == biggestpart)
                        {
                            found_one = true;
                            coord = new FCOORD((float)((blobcoords[blobindex + test_blob - 1].left() +
                                                        blobcoords[blobindex + test_blob - 1].right()) / 2.0),
                                               blobcoords[blobindex + test_blob - 1].bottom());
                            diff = m * coord.x() + c - coord.y();
                            if (diff < jumplimit && -diff < jumplimit)
                            {
                                close_one = true;
                            }
                        }
                    }
                    if (close_one)
                    {
                        // switch sides
                        partsizes[prevpart] -= runlength;
                        for (test_blob = startx; test_blob < blobindex; test_blob++)
                        {
                            partids[test_blob] = (byte)biggestpart;
                        }
                    }
                }
                prevpart = partids[blobindex];
                runlength = 1;
                startx = blobindex;
            }
            else
            {
                runlength++;
            }
        }
    }

    // oldbasel.cpp: get_ydiffs. Get the differences between the blobs and the spline, putting them in
    // ydiffs. The return value is the index of the blob in the middle of the "best behaved" region.
    internal static int get_ydiffs(TBOX[] blobcoords, int blobcount, QSPLINE spline, float[] ydiffs)
    {
        int blobindex;  // current blob
        int xcentre;    // xcoord
        int lastx;      // last xcentre
        float diffsum;  // sum of diffs
        float diff;     // current difference
        float drift;    // sum of spline steps
        float bestsum;  // smallest diffsum
        int bestindex;  // index of bestsum

        diffsum = 0.0f;
        bestindex = 0;
        bestsum = (float)int.MaxValue; // INT32_MAX
        drift = 0.0f;
        lastx = blobcoords[0].left();
        // do each blob in row
        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            // centre of blob
            xcentre = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) >> 1;
            // step functions in spline
            drift = (float)(drift + spline.step(lastx, xcentre));
            lastx = xcentre;
            diff = blobcoords[blobindex].bottom();
            diff = (float)(diff - spline.y(xcentre));
            diff = (float)(diff + drift);
            ydiffs[blobindex] = diff; // store difference
            if (blobindex > 2)
            {
                // remove old one
                diffsum -= ABS(ydiffs[blobindex - 3]);
            }
            diffsum += ABS(diff); // add new one
            if (blobindex >= 2 && diffsum < bestsum)
            {
                bestsum = diffsum;         // find min sum
                bestindex = blobindex - 1; // middle of set
            }
        }
        return bestindex;
    }

    // oldbasel.cpp: choose_partition. Choose a partition for the point and return the index.
    internal static int choose_partition(float diff, float[] partdiffs, int lastpart, float jumplimit,
                                         ref float drift, ref float lastdelta, ref int partcount)
    {
        int partition;    // partition no
        int bestpart;     // best new partition
        float bestdelta;  // best gap from a part
        float delta;      // diff from part

        if (lastpart < 0)
        {
            partdiffs[0] = diff;
            lastpart = 0; // first point
            drift = 0.0f;
            lastdelta = 0.0f;
        }
        // adjusted diff from part
        delta = diff - partdiffs[lastpart] - drift;
        if (ABS(delta) > jumplimit / 2)
        {
            // delta on part 0
            bestdelta = diff - partdiffs[0] - drift;
            bestpart = 0; // 0 best so far
            for (partition = 1; partition < partcount; partition++)
            {
                delta = diff - partdiffs[partition] - drift;
                if (ABS(delta) < ABS(bestdelta))
                {
                    bestdelta = delta;
                    bestpart = partition; // part with nearest jump
                }
            }
            delta = bestdelta;
            // too far away
            if (ABS(bestdelta) > jumplimit && partcount < MAXPARTS)
            {
                // and spare part left
                bestpart = partcount++; // best was new one
                // start new one
                partdiffs[bestpart] = diff - drift;
                delta = 0.0f;
            }
        }
        else
        {
            bestpart = lastpart; // best was last one
        }

        if (bestpart == lastpart && (ABS(delta - lastdelta) < jumplimit / 2 || ABS(delta) < jumplimit / 2))
        {
            // smooth the drift
            drift = (3 * drift + delta) / 3;
        }
        lastdelta = delta;

        return bestpart;
    }

    // oldbasel.cpp: partition_coords. Get the x,y coordinates of all points in the bestpart and put
    // them in xcoords,ycoords. Return the number of points found.
    internal static int partition_coords(TBOX[] blobcoords, int blobcount, byte[] partids, int bestpart,
                                         int[] xcoords, int[] ycoords)
    {
        int blobindex;  // no along text line
        int pointcount; // no of points

        pointcount = 0;
        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            if (partids[blobindex] == bestpart)
            {
                // centre of blob
                xcoords[pointcount] = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) >> 1;
                ycoords[pointcount++] = blobcoords[blobindex].bottom();
            }
        }
        return pointcount; // no of points found
    }

    // oldbasel.cpp: segment_spline. Segment the row at midpoints between maxima and minima of the x,y
    // pairs. The xstarts of the segments are returned and the number found.
    internal static int segment_spline(int[] xcoords, int[] ycoords, int degree, int pointcount, int[] xstarts)
    {
        int ptindex;                          // no along text line
        int segment;                          // partition no
        int lastmin;
        int lastmax;                          // possible turn points
        int[] turnpoints = new int[SPLINESIZE]; // good turning points
        int turncount;                        // no of turning points
        int max_x;                            // max specified coord

        xstarts[0] = xcoords[0] - 1; // leftmost defined pt
        max_x = xcoords[pointcount - 1] + 1;
        if (degree < 2)
        {
            pointcount = 0;
        }
        turncount = 0; // no turning points yet
        if (pointcount > 3)
        {
            ptindex = 1;
            lastmax = lastmin = 0; // start with first one
            while (ptindex < pointcount - 1 && turncount < SPLINESIZE - 1)
            {
                // minimum
                if (ycoords[ptindex - 1] > ycoords[ptindex] && ycoords[ptindex] <= ycoords[ptindex + 1])
                {
                    if (ycoords[ptindex] < ycoords[lastmax] - TURNLIMIT)
                    {
                        if (turncount == 0 || turnpoints[turncount - 1] != lastmax)
                        {
                            // new max point
                            turnpoints[turncount++] = lastmax;
                        }
                        lastmin = ptindex; // latest minimum
                    }
                    else if (ycoords[ptindex] < ycoords[lastmin])
                    {
                        lastmin = ptindex; // lower minimum
                    }
                }

                // maximum
                if (ycoords[ptindex - 1] < ycoords[ptindex] && ycoords[ptindex] >= ycoords[ptindex + 1])
                {
                    if (ycoords[ptindex] > ycoords[lastmin] + TURNLIMIT)
                    {
                        if (turncount == 0 || turnpoints[turncount - 1] != lastmin)
                        {
                            // new min point
                            turnpoints[turncount++] = lastmin;
                        }
                        lastmax = ptindex; // latest maximum
                    }
                    else if (ycoords[ptindex] > ycoords[lastmax])
                    {
                        lastmax = ptindex; // higher maximum
                    }
                }
                ptindex++;
            }
            // possible global min
            if (ycoords[ptindex] < ycoords[lastmax] - TURNLIMIT && (turncount == 0 || turnpoints[turncount - 1] != lastmax))
            {
                if (turncount < SPLINESIZE - 1)
                {
                    // 2 more turns
                    turnpoints[turncount++] = lastmax;
                }
                if (turncount < SPLINESIZE - 1)
                {
                    turnpoints[turncount++] = ptindex;
                }
            }
            else if (ycoords[ptindex] > ycoords[lastmin] + TURNLIMIT
                     // possible global max
                     && (turncount == 0 || turnpoints[turncount - 1] != lastmin))
            {
                if (turncount < SPLINESIZE - 1)
                {
                    // 2 more turns
                    turnpoints[turncount++] = lastmin;
                }
                if (turncount < SPLINESIZE - 1)
                {
                    turnpoints[turncount++] = ptindex;
                }
            }
            else if (turncount > 0 && turnpoints[turncount - 1] == lastmin && turncount < SPLINESIZE - 1)
            {
                if (ycoords[ptindex] > ycoords[lastmax])
                {
                    turnpoints[turncount++] = ptindex;
                }
                else
                {
                    turnpoints[turncount++] = lastmax;
                }
            }
            else if (turncount > 0 && turnpoints[turncount - 1] == lastmax && turncount < SPLINESIZE - 1)
            {
                if (ycoords[ptindex] < ycoords[lastmin])
                {
                    turnpoints[turncount++] = ptindex;
                }
                else
                {
                    turnpoints[turncount++] = lastmin;
                }
            }
        }

        ptindex = 0;
        for (segment = 1; segment < turncount; segment++)
        {
            // centre y coord
            lastmax = (ycoords[turnpoints[segment - 1]] + ycoords[turnpoints[segment]]) / 2;

            // fix alg so that it works with both rising and falling sections
            if (ycoords[turnpoints[segment - 1]] < ycoords[turnpoints[segment]])
            {
                // find rising y centre
                ptindex = turnpoints[segment - 1] + 1;
                while (ptindex < turnpoints[segment] && ycoords[ptindex + 1] <= lastmax)
                {
                    ptindex++;
                }
            }
            else
            {
                // find falling y centre
                ptindex = turnpoints[segment - 1] + 1;
                while (ptindex < turnpoints[segment] && ycoords[ptindex + 1] >= lastmax)
                {
                    ptindex++;
                }
            }

            // centre x
            xstarts[segment] = (xcoords[ptindex - 1] + xcoords[ptindex] + xcoords[turnpoints[segment - 1]] +
                                xcoords[turnpoints[segment]] + 2) / 4;
            // halfway between turns
        }

        xstarts[segment] = max_x;
        return segment; // no of splines
    }

    // oldbasel.cpp: split_stepped_spline. Re-segment the spline in cases where there is a big step
    // function. Return true if any were done.
    internal bool split_stepped_spline(QSPLINE baseline, float jumplimit, int[] xcoords, int[] xstarts,
                                       ref int segments)
    {
        bool doneany;       // return value
        int segment;        // partition no
        int startindex;
        int centreindex;
        int endindex;
        float leftcoord;
        float rightcoord;
        int leftindex;
        int rightindex;
        float step;         // spline step
        // The index arithmetic below keeps leftindex - 1 and rightindex - 1 inside
        // startindex..endindex only if the window is at least 4, and the window
        // has to be small enough to be multiplied by 3.
        int medianwin = Helpers.ClipToRange<int>(textord_spline_medianwin.Value, 4, short.MaxValue);

        doneany = false;
        startindex = 0;
        for (segment = 1; segment < segments - 1; segment++)
        {
            step = (float)baseline.step((xstarts[segment - 1] + xstarts[segment]) / 2.0,
                                        (xstarts[segment] + xstarts[segment + 1]) / 2.0);
            if (step < 0)
            {
                step = -step;
            }
            if (step > jumplimit)
            {
                while (xcoords[startindex] < xstarts[segment - 1])
                {
                    startindex++;
                }
                centreindex = startindex;
                while (xcoords[centreindex] < xstarts[segment])
                {
                    centreindex++;
                }
                endindex = centreindex;
                while (xcoords[endindex] < xstarts[segment + 1])
                {
                    endindex++;
                }
                if (segments >= SPLINESIZE)
                {
                    // Too many segments to resegment spline (debug message only).
                }
                else if (endindex - startindex >= medianwin * 3)
                {
                    while (centreindex - startindex < medianwin * 3 / 2)
                    {
                        centreindex++;
                    }
                    while (endindex - centreindex < medianwin * 3 / 2)
                    {
                        centreindex--;
                    }
                    leftindex = (startindex + startindex + centreindex) / 3;
                    rightindex = (centreindex + endindex + endindex) / 3;
                    leftcoord = (float)((xcoords[startindex] * 2 + xcoords[centreindex]) / 3.0);
                    rightcoord = (float)((xcoords[centreindex] + xcoords[endindex] * 2) / 3.0);
                    while (xcoords[leftindex] > leftcoord && leftindex - startindex > medianwin)
                    {
                        leftindex--;
                    }
                    while (xcoords[leftindex] < leftcoord && centreindex - leftindex > medianwin / 2)
                    {
                        leftindex++;
                    }
                    if (xcoords[leftindex] - leftcoord > leftcoord - xcoords[leftindex - 1])
                    {
                        leftindex--;
                    }
                    while (xcoords[rightindex] > rightcoord && rightindex - centreindex > medianwin / 2)
                    {
                        rightindex--;
                    }
                    while (xcoords[rightindex] < rightcoord && endindex - rightindex > medianwin)
                    {
                        rightindex++;
                    }
                    if (xcoords[rightindex] - rightcoord > rightcoord - xcoords[rightindex - 1])
                    {
                        rightindex--;
                    }
                    insert_spline_point(xstarts, segment, (xcoords[leftindex - 1] + xcoords[leftindex]) / 2,
                                        (xcoords[rightindex - 1] + xcoords[rightindex]) / 2, ref segments);
                    doneany = true;
                }
                // else: resegmenting failed, insufficient points (debug message only).
            }
        }
        return doneany;
    }

    // oldbasel.cpp: insert_spline_point. Insert a new spline point and shuffle up the others.
    internal static void insert_spline_point(int[] xstarts, int segment, int coord1, int coord2, ref int segments)
    {
        int index; // for shuffling

        for (index = segments; index > segment; index--)
        {
            xstarts[index + 1] = xstarts[index];
        }
        segments++;
        xstarts[segment] = coord1;
        xstarts[segment + 1] = coord2;
    }

    // oldbasel.cpp: find_lesser_parts. Average the step from the spline for the other partitions and
    // find the commonest partition which has a descender.
    internal static void find_lesser_parts(TO_ROW row, TBOX[] blobcoords, int blobcount, byte[] partids,
                                           int[] partsizes, int partcount, int bestpart)
    {
        int blobindex;                      // index of blob
        int partition;                      // current partition
        int xcentre;                        // centre of blob
        int poscount;                       // count of best up step
        int negcount;                       // count of best down step
        float[] partsteps = new float[MAXPARTS]; // average step to part
        float bestneg;                      // best down step
        int runlength;                      // length of bad run
        int biggestrun;                     // biggest bad run

        biggestrun = 0;
        for (partition = 0; partition < partcount; partition++)
        {
            partsteps[partition] = 0.0f; // zero accumulators
        }
        for (runlength = 0, blobindex = 0; blobindex < blobcount; blobindex++)
        {
            xcentre = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) >> 1;
            // in other parts
            int part_id = (int)partids[blobindex];
            if (part_id != bestpart)
            {
                runlength++; // run of non bests
                if (runlength > biggestrun)
                {
                    biggestrun = runlength;
                }
                partsteps[part_id] = (float)(partsteps[part_id] + (blobcoords[blobindex].bottom() - row.baseline.y(xcentre)));
            }
            else
            {
                runlength = 0;
            }
        }
        if (biggestrun > MAXBADRUN)
        {
            row.xheight = -1.0f; // failed
        }
        else
        {
            row.xheight = 1.0f; // success
        }
        poscount = negcount = 0;
        bestneg = 0.0f; // no step yet
        for (partition = 0; partition < partcount; partition++)
        {
            if (partition != bestpart)
            {
                // by jetsoft divide by zero possible
                if (partsizes[partition] == 0)
                {
                    partsteps[partition] = 0;
                }
                else
                {
                    partsteps[partition] /= partsizes[partition];
                }

                if (partsteps[partition] >= MINASCRISE && partsizes[partition] > poscount)
                {
                    poscount = partsizes[partition];
                }
                if (partsteps[partition] <= -MINASCRISE && partsizes[partition] > negcount)
                {
                    // ascender rise
                    bestneg = partsteps[partition];
                    // 2nd most popular
                    negcount = partsizes[partition];
                }
            }
        }
        // average x-height
        partsteps[bestpart] /= blobcount;
        row.descdrop = bestneg;
    }

    // oldbasel.cpp: old_first_xheight. Makes an x-height spline by copying the baseline and shifting
    // it. It estimates the x-height across the line to use as the shift. It also finds the ascender
    // height if it can.
    internal void old_first_xheight(TO_ROW row, TBOX[] blobcoords, int initialheight, int blobcount,
                                    QSPLINE baseline, float jumplimit)
    {
        int blobindex;                  // current blob
        STATS heightstat = new STATS(0, MAXHEIGHT - 1); // height statistics
        int height;                     // height of blob
        int xcentre;                    // centre of blob
        int lineheight;                 // approx xheight
        float ascenders;                // ascender sum
        int asccount;                   // no of ascenders
        float xsum;                     // xheight sum
        int xcount;                     // xheight count
        float diff;                     // height difference

        if (blobcount > 1)
        {
            for (blobindex = 0; blobindex < blobcount; blobindex++)
            {
                xcentre = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) / 2;
                // height of blob
                height = (int)(blobcoords[blobindex].top() - baseline.y(xcentre) + 0.5);
                if (height > initialheight * oldbl_xhfract.Value && height > textord_min_xheight.Value)
                {
                    heightstat.add(height, 1);
                }
            }
            if (heightstat.get_total() > 3)
            {
                lineheight = (int)heightstat.ile(0.25);
                if (lineheight <= 0)
                {
                    lineheight = (int)heightstat.ile(0.5);
                }
            }
            else
            {
                lineheight = initialheight;
            }
        }
        else
        {
            lineheight = (int)(blobcoords[0].top() -
                               baseline.y((blobcoords[0].left() + blobcoords[0].right()) / 2) + 0.5);
        }

        xsum = 0.0f;
        xcount = 0;
        ascenders = 0.0f;
        asccount = 0;
        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            xcentre = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) / 2;
            diff = (float)(blobcoords[blobindex].top() - baseline.y(xcentre));
            // is it ascender
            if (diff > lineheight + jumplimit)
            {
                ascenders += diff;
                asccount++; // count ascenders
            }
            else if (diff > lineheight - jumplimit)
            {
                xsum += diff; // mean xheight
                xcount++;
            }
        }
        if (xcount > 0)
        {
            xsum /= xcount; // average xheight
        }
        else
        {
            xsum = (float)lineheight; // guess it
        }
        row.xheight *= xsum;
        if (asccount > 0)
        {
            row.ascrise = ascenders / asccount - xsum;
        }
        else
        {
            row.ascrise = 0.0f; // had none
        }
        if (row.xheight == 0)
        {
            row.xheight = -1.0f;
        }
    }

    // oldbasel.cpp: make_first_xheight. Makes an x-height spline by copying the baseline and shifting
    // it. It estimates the x-height across the line to use as the shift. It also finds the ascender
    // height if it can.
    internal void make_first_xheight(TO_ROW row, TBOX[] blobcoords, int lineheight, int init_lineheight,
                                     int blobcount, QSPLINE baseline)
    {
        const int kBaselineTouch = 2;  // This really should change with resolution.
        const int kGoodStrength = 8;   // Strength of baseline-touching heights.
        const float kMinHeight = 0.25f; // Min fraction of lineheight to use.

        STATS heightstat = new STATS(0, HEIGHTBUCKETS - 1);
        int[] lefts = new int[HEIGHTBUCKETS];
        int[] rights = new int[HEIGHTBUCKETS];
        int[] modelist = new int[MODENUM];
        int blobindex;
        int mode_count = 0; // blobs to count in thr
        int sign_bit;
        int mode_threshold;

        sign_bit = row.xheight > 0 ? 1 : -1;

        for (blobindex = 0; blobindex < blobcount; blobindex++)
        {
            int xcenter = (blobcoords[blobindex].left() + blobcoords[blobindex].right()) / 2;
            float baseline_y = (float)baseline.y(xcenter); // the C++ name is base
            float bottomdiff = Math.Abs(baseline_y - blobcoords[blobindex].bottom());
            int strength = textord_ocropus_mode.Value && bottomdiff <= kBaselineTouch ? kGoodStrength : 1;
            int height = (int)(blobcoords[blobindex].top() - baseline_y + 0.5);
            if (blobcoords[blobindex].height() > init_lineheight * kMinHeight)
            {
                if (height > lineheight * oldbl_xhfract.Value && height > textord_min_xheight.Value)
                {
                    heightstat.add(height, strength);
                    if (height < HEIGHTBUCKETS)
                    {
                        if (xcenter > rights[height])
                        {
                            rights[height] = xcenter;
                        }
                        if (xcenter > 0 && (lefts[height] == 0 || xcenter < lefts[height]))
                        {
                            lefts[height] = xcenter;
                        }
                    }
                }
                mode_count += strength;
            }
        }

        mode_threshold = (int)(blobcount * 0.1);
        if (oldbl_dot_error_size.Value > 1 || oldbl_xhfix.Value)
        {
            mode_threshold = (int)(mode_count * 0.1);
        }

        find_top_modes(heightstat, HEIGHTBUCKETS, modelist, MODENUM);
        pick_x_height(row, modelist, lefts, rights, heightstat, mode_threshold);

        if (sign_bit < 0)
        {
            row.xheight = -row.xheight;
        }
    }

    // oldbasel.cpp: find_top_modes. Fill the input array with the indices of the top ten modes of the
    // input distribution.
    internal void find_top_modes(STATS stats, int statnum, int[] modelist, int modenum)
    {
        int mode_count;
        int last_i = 0;
        int last_max = int.MaxValue; // INT32_MAX
        int i;
        int mode;
        int total_max = 0;
        int mode_factor = textord_ocropus_mode.Value ? kMinModeFactorOcropus : kMinModeFactor;

        for (mode_count = 0; mode_count < modenum; mode_count++)
        {
            mode = 0;
            for (i = 0; i < statnum; i++)
            {
                if (stats.pile_count(i) > stats.pile_count(mode))
                {
                    if (stats.pile_count(i) < last_max || (stats.pile_count(i) == last_max && i > last_i))
                    {
                        mode = i;
                    }
                }
            }
            last_i = mode;
            last_max = stats.pile_count(last_i);
            total_max += last_max;
            if (last_max <= total_max / mode_factor)
            {
                mode = 0;
            }
            modelist[mode_count] = mode;
        }
    }

    // oldbasel.cpp: pick_x_height. Choose based on the height modes the best x height value.
    internal void pick_x_height(TO_ROW row, int[] modelist, int[] lefts, int[] rights, STATS heightstat,
                                int mode_threshold)
    {
        int x;
        int y;
        int z;
        float ratio;
        bool found_one_bigger = false;
        int best_x_height = 0;
        int best_asc = 0;
        int num_in_best = 0;
        bool ocropus = textord_ocropus_mode.Value;

        for (x = 0; x < MODENUM; x++)
        {
            for (y = 0; y < MODENUM; y++)
            {
                // Check for two modes
                if (modelist[x] != 0 && modelist[y] != 0 && heightstat.pile_count(modelist[x]) > mode_threshold &&
                    (!ocropus || Math.Min(rights[modelist[x]], rights[modelist[y]]) >
                                 Math.Max(lefts[modelist[x]], lefts[modelist[y]])))
                {
                    ratio = (float)modelist[y] / (float)modelist[x];
                    if (1.2 < ratio && ratio < 1.8)
                    {
                        // Two modes found
                        best_x_height = modelist[x];
                        num_in_best = heightstat.pile_count(modelist[x]);

                        // Try to get one higher
                        do
                        {
                            found_one_bigger = false;
                            for (z = 0; z < MODENUM; z++)
                            {
                                if (modelist[z] == best_x_height + 1 &&
                                    (!ocropus || Math.Min(rights[modelist[x]], rights[modelist[y]]) >
                                                 Math.Max(lefts[modelist[x]], lefts[modelist[y]])))
                                {
                                    ratio = (float)modelist[y] / (float)modelist[z];
                                    // Should be half of best
                                    if ((1.2 < ratio && ratio < 1.8) &&
                                        heightstat.pile_count(modelist[z]) > num_in_best * 0.5)
                                    {
                                        best_x_height++;
                                        found_one_bigger = true;
                                        break;
                                    }
                                }
                            }
                        }
                        while (found_one_bigger);

                        // try to get a higher ascender
                        best_asc = modelist[y];
                        num_in_best = heightstat.pile_count(modelist[y]);

                        // Try to get one higher
                        do
                        {
                            found_one_bigger = false;
                            for (z = 0; z < MODENUM; z++)
                            {
                                if (modelist[z] > best_asc &&
                                    (!ocropus || Math.Min(rights[modelist[x]], rights[modelist[y]]) >
                                                 Math.Max(lefts[modelist[x]], lefts[modelist[y]])))
                                {
                                    ratio = (float)modelist[z] / (float)best_x_height;
                                    // Should be half of best
                                    if ((1.2 < ratio && ratio < 1.8) &&
                                        heightstat.pile_count(modelist[z]) > num_in_best * 0.5)
                                    {
                                        best_asc = modelist[z];
                                        found_one_bigger = true;
                                        break;
                                    }
                                }
                            }
                        }
                        while (found_one_bigger);

                        row.xheight = (float)best_x_height;
                        row.ascrise = (float)best_asc - best_x_height;
                        return;
                    }
                }
            }
        }

        best_x_height = modelist[0]; // Single Mode found
        num_in_best = heightstat.pile_count(best_x_height);
        do
        {
            // Try to get one higher
            found_one_bigger = false;
            for (z = 1; z < MODENUM; z++)
            {
                // Should be half of best
                if (modelist[z] == best_x_height + 1 && heightstat.pile_count(modelist[z]) > num_in_best * 0.5)
                {
                    best_x_height++;
                    found_one_bigger = true;
                    break;
                }
            }
        }
        while (found_one_bigger);

        row.ascrise = 0.0f;
        row.xheight = (float)best_x_height;
        if (row.xheight == 0)
        {
            row.xheight = -1.0f;
        }
    }
}

// oldbasel.cpp: the members of Textord that the file defines. The parameters of the file are held by
// an OldBasel, created from the registry of the engine the first time the baselines are made.
internal sealed partial class Textord
{
    // The parameters of oldbasel.cpp, created on first use from the global registry.
    private OldBasel? oldbasel_;

    private OldBasel oldbasel => oldbasel_ ??= new OldBasel(ccstruct_.Params.GlobalParams);

    // oldbasel.cpp: Textord::make_old_baselines. Top level function to make baselines the old way.
    internal void make_old_baselines(TO_BLOCK block, float gradient)
    {
        QSPLINE? prev_baseline; // baseline of previous row
        TO_ROW row;             // current row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows());

        prev_baseline = null; // nothing yet
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            row = row_it.Data();
            find_textlines(block, row, 2, null);
            if (row.xheight <= 0 && prev_baseline != null)
            {
                find_textlines(block, row, 2, prev_baseline);
            }
            if (row.xheight > 0)
            {
                // was a good one
                prev_baseline = row.baseline;
            }
            else
            {
                prev_baseline = null;
            }
        }
        correlate_lines(block, gradient);
        block.block!.set_xheight((int)block.xheight);
    }

    // oldbasel.cpp: Textord::correlate_lines. Correlate the x-heights and ascender heights of a block
    // to fill-in the ascender height and descender height for rows without one. Also fix baselines of
    // rows without a decent fit.
    internal void correlate_lines(TO_BLOCK block, float gradient)
    {
        int rowcount;   // no of rows to do
        int rowindex;   // no of row
        TO_ROW_IT row_it = new TO_ROW_IT(block.get_rows()); // iterator

        rowcount = row_it.Length();
        if (rowcount == 0)
        {
            // default value
            block.xheight = block.line_size;
            return; // none to do
        }
        // array of ptrs
        TO_ROW[] rows = new TO_ROW[rowcount];
        rowindex = 0;
        for (row_it.MarkCyclePt(); !row_it.CycledList(); row_it.Forward())
        {
            // make array
            rows[rowindex++] = row_it.Data();
        }

        // try to fix bad lines
        correlate_neighbours(block, rows, rowcount);

        if (oldbasel.textord_really_old_xheight.Value || oldbasel.textord_old_xheight.Value)
        {
            block.xheight = (float)correlate_with_stats(rows, rowcount, block);
            if (block.xheight <= 0)
            {
                block.xheight = (float)(block.line_size * CCStructBase.kXHeightFraction);
            }
            if (block.xheight < oldbasel.textord_min_xheight.Value)
            {
                block.xheight = (float)oldbasel.textord_min_xheight.Value;
            }
        }
        else
        {
            compute_block_xheight(block, gradient);
        }
    }

    // oldbasel.cpp: Textord::correlate_neighbours. Try to fix rows that had a bad spline fit by using
    // neighbours.
    internal void correlate_neighbours(TO_BLOCK block, TO_ROW[] rows, int rowcount)
    {
        TO_ROW row;      // current row
        int rowindex;    // no of row
        int otherrow;    // second row
        int upperrow;    // row above to use
        int lowerrow;    // row below to use

        for (rowindex = 0; rowindex < rowcount; rowindex++)
        {
            row = rows[rowindex]; // current row
            if (row.xheight < 0)
            {
                // quadratic failed
                for (otherrow = rowindex - 2;
                     otherrow >= 0 && (rows[otherrow].xheight < 0.0 ||
                                       !row.baseline.overlap(rows[otherrow].baseline, OldBasel.MAXOVERLAP));
                     otherrow--)
                {
                }
                upperrow = otherrow; // decent row above
                for (otherrow = rowindex + 1;
                     otherrow < rowcount && (rows[otherrow].xheight < 0.0 ||
                                             !row.baseline.overlap(rows[otherrow].baseline, OldBasel.MAXOVERLAP));
                     otherrow++)
                {
                }
                lowerrow = otherrow; // decent row below
                if (upperrow >= 0)
                {
                    find_textlines(block, row, 2, rows[upperrow].baseline);
                }
                if (row.xheight < 0 && lowerrow < rowcount)
                {
                    find_textlines(block, row, 2, rows[lowerrow].baseline);
                }
                if (row.xheight < 0)
                {
                    if (upperrow >= 0)
                    {
                        find_textlines(block, row, 1, rows[upperrow].baseline);
                    }
                    else if (lowerrow < rowcount)
                    {
                        find_textlines(block, row, 1, rows[lowerrow].baseline);
                    }
                }
            }
        }

        for (rowindex = 0; rowindex < rowcount; rowindex++)
        {
            row = rows[rowindex]; // current row
            if (row.xheight < 0)
            {
                // linear failed
                // make do
                row.xheight = -row.xheight;
            }
        }
    }

    // oldbasel.cpp: Textord::correlate_with_stats. Correlate the x-heights and ascender heights of a
    // block to fill-in the ascender height and descender height for rows without one.
    internal int correlate_with_stats(TO_ROW[] rows, int rowcount, TO_BLOCK block)
    {
        TO_ROW row;            // current row
        int rowindex;          // no of row
        float lineheight;      // mean x-height
        float ascheight;       // average ascenders
        float minascheight;    // min allowed ascheight
        int xcount;            // no of samples for xheight
        float fullheight;      // mean top height
        int fullcount;         // no of samples
        float descheight;      // mean descender drop
        float mindescheight;   // min allowed descheight
        int desccount;         // no of samples

        // no samples
        xcount = fullcount = desccount = 0;
        lineheight = ascheight = fullheight = descheight = 0.0f;
        for (rowindex = 0; rowindex < rowcount; rowindex++)
        {
            row = rows[rowindex]; // current row
            if (row.ascrise > 0.0)
            {
                // got ascenders?
                lineheight += row.xheight; // average x-heights
                ascheight += row.ascrise;  // average ascenders
                xcount++;
            }
            else
            {
                fullheight += row.xheight; // assume full height
                fullcount++;
            }
            if (row.descdrop < 0.0)
            {
                // got descenders?
                // average descenders
                descheight += row.descdrop;
                desccount++;
            }
        }

        if (xcount > 0 && (!oldbasel.oldbl_corrfix.Value || xcount >= fullcount))
        {
            lineheight /= xcount; // average x-height
            // average caps height
            fullheight = lineheight + ascheight / xcount;
            // must be decent size
            if (fullheight < lineheight * (1 + OldBasel.MIN_ASC_FRACTION))
            {
                fullheight = (float)(lineheight * (1 + OldBasel.MIN_ASC_FRACTION));
            }
        }
        else
        {
            fullheight /= fullcount; // average max height
            // guess x-height
            lineheight = (float)(fullheight * OldBasel.X_HEIGHT_FRACTION);
        }
        if (desccount > 0 && (!oldbasel.oldbl_corrfix.Value || desccount >= rowcount / 2))
        {
            descheight /= desccount; // average descenders
        }
        else
        {
            // guess descenders
            descheight = (float)(-lineheight * OldBasel.DESCENDER_FRACTION);
        }

        if (lineheight > 0.0f)
        {
            block.block!.set_cell_over_xheight((fullheight - descheight) / lineheight);
        }

        minascheight = (float)(lineheight * OldBasel.MIN_ASC_FRACTION);
        mindescheight = (float)(-lineheight * OldBasel.MIN_DESC_FRACTION);
        for (rowindex = 0; rowindex < rowcount; rowindex++)
        {
            row = rows[rowindex]; // do each row
            row.all_caps = false;
            if (row.ascrise / row.xheight < OldBasel.MIN_ASC_FRACTION)
            {
                // no ascenders
                if (row.xheight >= lineheight * (1 - OldBasel.MAXHEIGHTVARIANCE) &&
                    row.xheight <= lineheight * (1 + OldBasel.MAXHEIGHTVARIANCE))
                {
                    row.ascrise = fullheight - lineheight;
                    // set to average
                    row.xheight = lineheight;
                }
                else if (row.xheight >= fullheight * (1 - OldBasel.MAXHEIGHTVARIANCE) &&
                         row.xheight <= fullheight * (1 + OldBasel.MAXHEIGHTVARIANCE))
                {
                    row.ascrise = row.xheight - lineheight;
                    // set to average
                    row.xheight = lineheight;
                    row.all_caps = true;
                }
                else
                {
                    row.ascrise = (fullheight - lineheight) * row.xheight / fullheight;
                    // scale it
                    row.xheight -= row.ascrise;
                    row.all_caps = true;
                }
                if (row.ascrise < minascheight)
                {
                    row.ascrise = (float)(row.xheight * ((1.0 - OldBasel.X_HEIGHT_FRACTION) / OldBasel.X_HEIGHT_FRACTION));
                }
            }
            if (row.descdrop > mindescheight)
            {
                if (row.xheight >= lineheight * (1 - OldBasel.MAXHEIGHTVARIANCE) &&
                    row.xheight <= lineheight * (1 + OldBasel.MAXHEIGHTVARIANCE))
                {
                    // set to average
                    row.descdrop = descheight;
                }
                else
                {
                    row.descdrop = (float)(-row.xheight * OldBasel.DESCENDER_FRACTION);
                }
            }
        }
        return (int)lineheight; // block xheight
    }

    // oldbasel.cpp: Textord::find_textlines. Compute the baseline for the given row.
    internal void find_textlines(TO_BLOCK block, TO_ROW row, int degree, QSPLINE? spline)
    {
        int partcount = 0;                       // no of partitions of
        bool holed_line = false;                 // lost too many blobs
        int bestpart;                            // biggest partition
        int[] partsizes = new int[OldBasel.MAXPARTS]; // no in each partition
        int lineheight;                          // guessed x-height
        float jumplimit;                         // allowed delta change
        int blobcount;                           // no of blobs on line
        int pointcount;                          // no of coords
        int[] xstarts = new int[OldBasel.SPLINESIZE + 1]; // segment boundaries
        int segments;                            // no of segments
        BLOCK blk = block.block!;                // the real block of the row

        // no of blobs in row
        blobcount = row.blob_list().Length();
        // partition no of each blob
        byte[] partids = new byte[blobcount];
        // useful sample points
        int[] xcoords = new int[blobcount];
        // useful sample points
        int[] ycoords = new int[blobcount];
        // edges of blob rectangles
        TBOX[] blobcoords = new TBOX[blobcount];
        // diffs from 1st approx
        float[] ydiffs = new float[blobcount];

        lineheight = oldbasel.get_blob_coords(row, (int)block.line_size, blobcoords, ref holed_line, ref blobcount);
        // limit for line change
        jumplimit = (float)(lineheight * oldbasel.textord_oldbl_jumplimit.Value);
        if (jumplimit < OldBasel.MINASCRISE)
        {
            jumplimit = (float)OldBasel.MINASCRISE;
        }

        if (holed_line)
        {
            OldBasel.make_holed_baseline(blobcoords, blobcount, spline, row.baseline, row.line_m());
        }
        else
        {
            oldbasel.make_first_baseline(blobcoords, blobcount, xcoords, ycoords, spline, row.baseline, jumplimit);
        }
        if (blobcount > 1)
        {
            bestpart = oldbasel.partition_line(blobcoords, blobcount, ref partcount, partids, partsizes,
                                               row.baseline, jumplimit, ydiffs);
            pointcount = OldBasel.partition_coords(blobcoords, blobcount, partids, bestpart, xcoords, ycoords);
            segments = OldBasel.segment_spline(xcoords, ycoords, degree, pointcount, xstarts);
            if (!holed_line)
            {
                do
                {
                    row.baseline.operator_assign(new QSPLINE(xstarts, segments, xcoords, ycoords, pointcount, degree));
                }
                while (oldbasel.textord_oldbl_split_splines.Value &&
                       oldbasel.split_stepped_spline(row.baseline, jumplimit / 2, xcoords, xstarts, ref segments));
            }
            OldBasel.find_lesser_parts(row, blobcoords, blobcount, partids, partsizes, partcount, bestpart);
        }
        else
        {
            row.xheight = -1.0f; // failed
            row.descdrop = 0.0f;
            row.ascrise = 0.0f;
        }
        row.baseline.extrapolate(row.line_m(), blk.pdblk.bounding_box().left(), blk.pdblk.bounding_box().right());

        if (oldbasel.textord_really_old_xheight.Value)
        {
            oldbasel.old_first_xheight(row, blobcoords, lineheight, blobcount, row.baseline, jumplimit);
        }
        else if (oldbasel.textord_old_xheight.Value)
        {
            oldbasel.make_first_xheight(row, blobcoords, lineheight, (int)block.line_size, blobcount, row.baseline);
        }
        else
        {
            compute_row_xheight(row, blk.classify_rotation(), row.line_m(), (int)block.line_size);
        }
    }
}
