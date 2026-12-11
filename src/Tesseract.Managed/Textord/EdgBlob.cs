// Port of Tesseract 5.5.5 src/textord/edgblob.h and edgblob.cpp: OL_BUCKETS, extract_edges and
// outlines_to_blobs, which gather the outlines of a block into blobs.
//
// Not ported: the tprintf output that edges_debug switches on (it has no effect on the result).
//
// Notes on fidelity:
// - The edges_* parameters are file-scope parameters upstream (static BOOL_VAR and friends); here
//   EdgBlob finds them in the parameter registry of the engine by name.
// - The coordinates xmin ... ymax and the loop variables of the bucket scans are TDimension
//   (int16_t) in the C++ code; they are short here.
// - OL_BUCKETS::buckets is a std::vector<C_OUTLINE_LIST> and it is an iterator into it; it is an
//   index here (the end iterator is buckets.Length).

using System;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;
using Image = Tesseract.CCStruct.Image;

namespace Tesseract.Textord;

/// <summary>The edges_* parameters of edgblob.cpp.</summary>
internal sealed class EdgBlobParams
{
    // Control parameters used in outline_complexity(), which rejects an outline
    // if any one of the 3 conditions is satisfied:
    //  - number of children exceeds edges_max_children_per_outline
    //  - number of nested layers exceeds edges_max_children_layers
    //  - joint complexity exceeds edges_children_count_limit(as in child_count())
    internal readonly BoolParam edges_use_new_outline_complexity;
    internal readonly IntParam edges_max_children_per_outline;
    internal readonly IntParam edges_max_children_layers;
    internal readonly BoolParam edges_debug;
    internal readonly IntParam edges_children_per_grandchild;
    internal readonly IntParam edges_children_count_limit;
    internal readonly BoolParam edges_children_fix;
    internal readonly IntParam edges_min_nonhole;
    internal readonly IntParam edges_patharea_ratio;
    internal readonly DoubleParam edges_childarea;
    internal readonly DoubleParam edges_boxarea;

    // edgblob.cpp: the static *_VAR declarations, found in the registry by name.
    internal EdgBlobParams(ParamsVectors globalParams)
    {
        edges_use_new_outline_complexity = ParamsLookup.FindBool(globalParams, "edges_use_new_outline_complexity");
        edges_max_children_per_outline = ParamsLookup.FindInt(globalParams, "edges_max_children_per_outline");
        edges_max_children_layers = ParamsLookup.FindInt(globalParams, "edges_max_children_layers");
        edges_debug = ParamsLookup.FindBool(globalParams, "edges_debug");
        edges_children_per_grandchild = ParamsLookup.FindInt(globalParams, "edges_children_per_grandchild");
        edges_children_count_limit = ParamsLookup.FindInt(globalParams, "edges_children_count_limit");
        edges_children_fix = ParamsLookup.FindBool(globalParams, "edges_children_fix");
        edges_min_nonhole = ParamsLookup.FindInt(globalParams, "edges_min_nonhole");
        edges_patharea_ratio = ParamsLookup.FindInt(globalParams, "edges_patharea_ratio");
        edges_childarea = ParamsLookup.FindDouble(globalParams, "edges_childarea");
        edges_boxarea = ParamsLookup.FindDouble(globalParams, "edges_boxarea");
    }
}

/// <summary>An array of buckets for associating outlines into blobs (edgblob.h: OL_BUCKETS).</summary>
internal sealed class OL_BUCKETS
{
    // edgblob.cpp: BUCKETSIZE.
    private const int BUCKETSIZE = 16;

    private readonly EdgBlobParams p;
    private readonly short bxdim;                    // size of array
    private readonly short bydim;
    private readonly C_OUTLINE_LIST[] buckets;       // array of buckets
    private readonly ICOORD bl;                      // corners
    private ICOORD tr;
    private int it;                                  // for extraction scan

    // edgblob.cpp: OL_BUCKETS::OL_BUCKETS.
    // Construct an array of buckets for associating outlines into blobs.
    internal OL_BUCKETS(ICOORD bleft, // corners
                        ICOORD tright,
                        EdgBlobParams parameters)
    {
        p = parameters;
        bxdim = unchecked((short)((tright.x() - bleft.x()) / BUCKETSIZE + 1));
        bydim = unchecked((short)((tright.y() - bleft.y()) / BUCKETSIZE + 1));
        buckets = new C_OUTLINE_LIST[bxdim * bydim];
        for (int i = 0; i < buckets.Length; ++i)
        {
            buckets[i] = new C_OUTLINE_LIST();
        }
        bl = bleft;
        tr = tright;
        it = buckets.Length;
    }

    // edgblob.cpp: OL_BUCKETS::operator().
    // Return a pointer to a list of C_OUTLINEs corresponding to the given pixel coordinates.
    internal C_OUTLINE_LIST this_(short x, // image coords
                                  short y)
    {
        return buckets[(y - bl.y()) / BUCKETSIZE * bxdim + (x - bl.x()) / BUCKETSIZE];
    }

    // edgblob.cpp: OL_BUCKETS::start_scan.
    internal C_OUTLINE_LIST? start_scan()
    {
        return scan_next(0);
    }

    // edgblob.cpp: OL_BUCKETS::scan_next().
    internal C_OUTLINE_LIST? scan_next()
    {
        return scan_next(it);
    }

    // edgblob.cpp: OL_BUCKETS::scan_next(iterator).
    private C_OUTLINE_LIST? scan_next(int in_it)
    {
        it = in_it;
        while (it < buckets.Length && buckets[it].Empty())
        {
            ++it;
        }
        if (it == buckets.Length)
        {
            return null;
        }
        return buckets[it];
    }

    // edgblob.cpp: OL_BUCKETS::outline_complexity.
    //
    // This is the new version of count_child.
    //
    // The goal of this function is to determine if an outline and its
    // interiors could be part of a character blob.  This is done by
    // computing a "complexity" index for the outline, which is the return
    // value of this function, and checking it against a threshold.
    // The max_count is used for short-circuiting the recursion and forcing
    // a rejection that guarantees to fail the threshold test.
    // The complexity F for outline X with N children X[i] is
    //   F(X) = N + sum_i F(X[i]) * edges_children_per_grandchild
    // so each layer of nesting increases complexity exponentially.
    // An outline can be rejected as a text blob candidate if its complexity
    // is too high, has too many children(likely a container), or has too
    // many layers of nested inner loops.  This has the side-effect of
    // flattening out boxed or reversed video text regions.
    internal int outline_complexity(C_OUTLINE outline, // parent outline
                                    int max_count,     // max output
                                    short depth)       // recursion depth
    {
        short xmin, xmax;       // coord limits
        short ymin, ymax;
        C_OUTLINE child;        // current child
        int child_count;        // no of children
        int grandchild_count;   // no of grandchildren
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(); // search iterator

        TBOX olbox = outline.bounding_box();
        xmin = unchecked((short)((olbox.left() - bl.x()) / BUCKETSIZE));
        xmax = unchecked((short)((olbox.right() - bl.x()) / BUCKETSIZE));
        ymin = unchecked((short)((olbox.bottom() - bl.y()) / BUCKETSIZE));
        ymax = unchecked((short)((olbox.top() - bl.y()) / BUCKETSIZE));
        child_count = 0;
        grandchild_count = 0;
        if (++depth > p.edges_max_children_layers) // nested loops are too deep
        {
            return max_count + depth;
        }

        for (short yindex = ymin; yindex <= ymax; yindex++)
        {
            for (short xindex = xmin; xindex <= xmax; xindex++)
            {
                child_it.SetToList(buckets[yindex * bxdim + xindex]);
                if (child_it.Empty())
                {
                    continue;
                }
                for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
                {
                    child = child_it.Data();
                    if (ReferenceEquals(child, outline) || !(child < outline))
                    {
                        continue;
                    }
                    child_count++;

                    if (child_count > p.edges_max_children_per_outline) // too fragmented
                    {
                        return max_count + child_count;
                    }

                    // Compute the "complexity" of each child recursively
                    int remaining_count = max_count - child_count - grandchild_count;
                    if (remaining_count > 0)
                    {
                        grandchild_count += p.edges_children_per_grandchild *
                                            outline_complexity(child, remaining_count, depth);
                    }
                    if (child_count + grandchild_count > max_count) // too complex
                    {
                        return child_count + grandchild_count;
                    }
                }
            }
        }
        return child_count + grandchild_count;
    }

    // edgblob.cpp: OL_BUCKETS::count_children.
    // Find number of descendants of this outline.
    // TODO(rays) Merge with outline_complexity.
    internal int count_children(C_OUTLINE outline, // parent outline
                                int max_count)     // max output
    {
        bool parent_box;      // could it be boxy
        short xmin, xmax;     // coord limits
        short ymin, ymax;
        C_OUTLINE child;      // current child
        int child_count;      // no of children
        int grandchild_count; // no of grandchildren
        int parent_area;      // potential box
        float max_parent_area; // potential box
        int child_area;       // current child
        int child_length;     // current child
        TBOX olbox;
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(); // search iterator

        olbox = outline.bounding_box();
        xmin = unchecked((short)((olbox.left() - bl.x()) / BUCKETSIZE));
        xmax = unchecked((short)((olbox.right() - bl.x()) / BUCKETSIZE));
        ymin = unchecked((short)((olbox.bottom() - bl.y()) / BUCKETSIZE));
        ymax = unchecked((short)((olbox.top() - bl.y()) / BUCKETSIZE));
        child_count = 0;
        grandchild_count = 0;
        parent_area = 0;
        max_parent_area = 0;
        parent_box = true;
        for (short yindex = ymin; yindex <= ymax; yindex++)
        {
            for (short xindex = xmin; xindex <= xmax; xindex++)
            {
                child_it.SetToList(buckets[yindex * bxdim + xindex]);
                if (child_it.Empty())
                {
                    continue;
                }
                for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
                {
                    child = child_it.Data();
                    if (!ReferenceEquals(child, outline) && child < outline)
                    {
                        child_count++;
                        if (child_count <= max_count)
                        {
                            // Avoid an integer division by zero if the parameter is not
                            // positive.
                            int max_grand =
                                p.edges_children_per_grandchild > 0
                                    ? (max_count - child_count) / p.edges_children_per_grandchild
                                    : 0;
                            if (max_grand > 0)
                            {
                                grandchild_count += count_children(child, max_grand) *
                                                    p.edges_children_per_grandchild;
                            }
                            else
                            {
                                grandchild_count += count_children(child, 1);
                            }
                        }
                        if (child_count + grandchild_count > max_count)
                        {
                            return child_count + grandchild_count;
                        }
                        if (parent_area == 0)
                        {
                            parent_area = outline.outer_area();
                            if (parent_area < 0)
                            {
                                parent_area = -parent_area;
                            }
                            max_parent_area = (float)(outline.bounding_box().area() * p.edges_boxarea.Value);
                            if (parent_area < max_parent_area)
                            {
                                parent_box = false;
                            }
                        }
                        if (parent_box &&
                            (!p.edges_children_fix ||
                             child.bounding_box().height() > p.edges_min_nonhole))
                        {
                            child_area = child.outer_area();
                            if (child_area < 0)
                            {
                                child_area = -child_area;
                            }
                            if (p.edges_children_fix)
                            {
                                if (parent_area - child_area < max_parent_area)
                                {
                                    parent_box = false;
                                    continue;
                                }
                                if (grandchild_count > 0)
                                {
                                    return max_count + 1;
                                }
                                child_length = child.pathlength();
                                if (child_length * child_length >
                                    child_area * p.edges_patharea_ratio)
                                {
                                    return max_count + 1;
                                }
                            }
                            if (child_area < child.bounding_box().area() * p.edges_childarea.Value)
                            {
                                return max_count + 1;
                            }
                        }
                    }
                }
            }
        }
        return child_count + grandchild_count;
    }

    // edgblob.cpp: OL_BUCKETS::extract_children.
    // Find number of descendants of this outline.
    internal void extract_children(C_OUTLINE outline, // parent outline
                                   C_OUTLINE_IT it)   // destination iterator
    {
        short xmin, xmax; // coord limits
        short ymin, ymax;
        TBOX olbox;
        C_OUTLINE_IT child_it = new C_OUTLINE_IT(); // search iterator

        olbox = outline.bounding_box();
        xmin = unchecked((short)((olbox.left() - bl.x()) / BUCKETSIZE));
        xmax = unchecked((short)((olbox.right() - bl.x()) / BUCKETSIZE));
        ymin = unchecked((short)((olbox.bottom() - bl.y()) / BUCKETSIZE));
        ymax = unchecked((short)((olbox.top() - bl.y()) / BUCKETSIZE));
        for (short yindex = ymin; yindex <= ymax; yindex++)
        {
            for (short xindex = xmin; xindex <= xmax; xindex++)
            {
                child_it.SetToList(buckets[yindex * bxdim + xindex]);
                for (child_it.MarkCyclePt(); !child_it.CycledList(); child_it.Forward())
                {
                    if (child_it.Data() < outline)
                    {
                        it.AddAfterThenMove(child_it.Extract()!);
                    }
                }
            }
        }
    }
}

/// <summary>extract_edges and outlines_to_blobs of edgblob.cpp.</summary>
internal sealed class EdgBlob
{
    private readonly EdgBlobParams p;

    // The free list of crack edges and the lines of block_edges, kept between blocks and pages.
    private readonly ScanEdg.ScanEdgScratch scan_scratch = new ScanEdg.ScanEdgScratch();

    // The parameters are found in the registry of the engine.
    internal EdgBlob(ParamsVectors globalParams)
    {
        p = new EdgBlobParams(globalParams);
    }

    // edgblob.cpp: extract_edges.
    internal void extract_edges(Image pix,   // thresholded image
                                BLOCK block) // block to scan
    {
        C_OUTLINE_LIST outlines = new C_OUTLINE_LIST(); // outlines in block
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(outlines);

        ScanEdg.block_edges(pix, block.pdblk, out_it, scan_scratch);
        ICOORD bleft;  // block box
        ICOORD tright;
        block.pdblk.bounding_box(out bleft, out tright);
        // make blobs
        outlines_to_blobs(block, bleft, tright, outlines);
    }

    // edgblob.cpp: fill_buckets.
    private static void fill_buckets(C_OUTLINE_LIST outlines, // outlines in block
                                     OL_BUCKETS buckets)      // output buckets
    {
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(outlines); // iterator
        C_OUTLINE_IT bucket_it = new C_OUTLINE_IT();      // iterator in bucket

        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            C_OUTLINE outline = out_it.Extract()!; // take off list
            // get box
            TBOX ol_box = outline.bounding_box();
            bucket_it.SetToList(buckets.this_(ol_box.left(), ol_box.bottom()));
            bucket_it.AddToEnd(outline);
        }
    }

    // edgblob.cpp: capture_children.
    //
    // Find all neighbouring outlines that are children of this outline
    // and either move them to the output list or declare this outline
    // illegal and return false.
    private bool capture_children(OL_BUCKETS buckets, // bucket sort class
                                  C_OUTLINE_IT blob_it) // output outlines
    {
        // master outline
        C_OUTLINE outline = blob_it.Data();
        // no of children
        int child_count;
        if (p.edges_use_new_outline_complexity)
        {
            child_count = buckets.outline_complexity(outline, p.edges_children_count_limit, 0);
        }
        else
        {
            child_count = buckets.count_children(outline, p.edges_children_count_limit);
        }
        if (child_count > p.edges_children_count_limit)
        {
            return false;
        }

        if (child_count > 0)
        {
            buckets.extract_children(outline, blob_it);
        }
        return true;
    }

    // edgblob.cpp: empty_buckets.
    //
    // Run the edge detector over the block and return a list of blobs.
    private void empty_buckets(BLOCK block,         // block to scan
                               OL_BUCKETS buckets)  // output buckets
    {
        C_OUTLINE_LIST outlines = new C_OUTLINE_LIST(); // outlines in block
        // iterator
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(outlines);
        C_OUTLINE_LIST? start_scan = buckets.start_scan();
        if (start_scan == null)
        {
            return;
        }
        C_OUTLINE_IT bucket_it = new C_OUTLINE_IT(start_scan);
        C_BLOB_IT good_blobs = new C_BLOB_IT(block.blob_list());
        C_BLOB_IT junk_blobs = new C_BLOB_IT(block.reject_blobs());

        while (!bucket_it.Empty())
        {
            out_it.SetToList(outlines);
            C_OUTLINE_IT parent_it = new C_OUTLINE_IT(); // parent outline
            do
            {
                parent_it = new C_OUTLINE_IT(bucket_it); // find outermost
                do
                {
                    bucket_it.Forward();
                } while (!bucket_it.AtFirst() &&
                         !(parent_it.Data() < bucket_it.Data()));
            } while (!bucket_it.AtFirst());

            // move to new list
            out_it.AddAfterThenMove(parent_it.Extract()!);
            // healthy blob
            bool good_blob = capture_children(buckets, out_it);
            C_BLOB.ConstructBlobsFromOutlines(good_blob, outlines, good_blobs, junk_blobs);

            C_OUTLINE_LIST? l = buckets.scan_next();
            if (l != null)
            {
                bucket_it.SetToList(l);
            }
            else
            {
                break;
            }
        }
    }

    // edgblob.cpp: outlines_to_blobs.
    //
    // Gather together outlines into blobs using the usual bucket sort.
    internal void outlines_to_blobs(BLOCK block, // block to scan
                                    ICOORD bleft, ICOORD tright, C_OUTLINE_LIST outlines)
    {
        // make buckets
        OL_BUCKETS buckets = new OL_BUCKETS(bleft, tright, p);

        fill_buckets(outlines, buckets);
        empty_buckets(block, buckets);
    }
}
