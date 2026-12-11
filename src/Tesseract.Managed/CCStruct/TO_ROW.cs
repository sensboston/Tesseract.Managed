// Port of Tesseract 5.5.5 src/ccstruct/blobbox.h and blobbox.cpp, part 2: TO_ROW, the row of blobs
// textord builds before the real ROW exists, and its list types.
//
// Not ported:
// - TO_ROW::print: tprintf debug output.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - TO_ROW_LIST is an ELIST2 (doubly linked) upstream: IntrusiveList here.
// - rep_words is a WERD_LIST (ELIST2), char_cells an ICOORDELT_LIST (ELIST).
// - The float members and the float arithmetic of the constructor, add_blob and set_parallel_line
//   follow the C++ expression types exactly (std::sqrt of a float is the float square root).
// - merged and the scalar members are the public members of upstream; the private ones (blobs,
//   y_min, ...) are private here too and read through the accessors.

using System;
using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;
using WERD_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.CCStruct.WERD>;

namespace Tesseract.CCStruct;

/// <summary>A row of blobs under construction (blobbox.h: TO_ROW).</summary>
internal sealed class TO_ROW : IntrusiveList<TO_ROW>.Link
{
    // blobbox.h: TO_ROW::kErrorWeight.
    internal const int kErrorWeight = 3;

    // blobbox.cpp: PROJECTION_MARGIN. Arbitrary.
    private const int PROJECTION_MARGIN = 10;

    // true when dead
    internal bool merged;
    internal bool all_caps;             // had no ascenders
    internal bool used_dm_model;        // in guessing pitch
    internal int projection_left;       // start of projection
    internal int projection_right;      // start of projection
    internal PITCH_TYPE pitch_decision; // how strong is decision
    internal float fixed_pitch;         // pitch or 0
    internal float fp_space;            // sp if fixed pitch
    internal float fp_nonsp;            // nonsp if fixed pitch
    internal float pr_space;            // sp if prop
    internal float pr_nonsp;            // non sp if prop
    internal float spacing;             // to "next" row
    internal float xheight;             // of line
    internal int xheight_evidence;      // number of blobs of height xheight
    internal float ascrise;             // ascenders
    internal float descdrop;            // descenders
    internal float body_size;           // of CJK characters.  Assumed to be
                                        // xheight+ascrise for non-CJK text.
    internal int min_space;             // min size for real space
    internal int max_nonspace;          // max size of non-space
    internal int space_threshold;       // space vs nonspace
    internal float kern_size;           // average non-space
    internal float space_size;          // average space
    internal WERD_LIST rep_words = new WERD_LIST();           // repeated chars
    internal ICOORDELT_LIST char_cells = new ICOORDELT_LIST(); // fixed pitch cells
    internal QSPLINE baseline = new QSPLINE();                // curved baseline
    internal STATS projection = new STATS();                  // vertical projection

    private readonly BLOBNBOX_LIST blobs = new BLOBNBOX_LIST(); // blobs in row
    private float y_min;         // coords
    private float y_max;
    private float initial_y_min;
    private float m, c;          // line spec
    private float error;         // line error
    private float para_c;        // constrained fit
    private float para_error;
    private float y_origin;      // rotated para_c;
    private float credibility;   // baseline believability
    private int num_repeated_sets_; // number of sets of repeated blobs
                                    // set to -1 if we have not searched
                                    // for repeated blobs in this row yet

    // blobbox.h: TO_ROW::TO_ROW(). Empty.
    internal TO_ROW()
    {
        clear();
    }

    // blobbox.cpp: TO_ROW::TO_ROW(BLOBNBOX *, float, float, float).
    // Constructor to make a row from a blob.
    internal TO_ROW(BLOBNBOX blob, // first blob
                    float top,     // corrected top
                    float bottom,  // of row
                    float row_size) // ideal
    {
        clear();
        y_min = bottom;
        y_max = top;
        initial_y_min = bottom;

        float diff;                           // in size
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs); // list of blobs

        it.AddToEnd(blob);
        diff = top - bottom - row_size;
        if (diff > 0)
        {
            y_max -= diff / 2;
            y_min += diff / 2;
        }
        // very small object
        else if ((top - bottom) * 3 < row_size)
        {
            diff = row_size / 3 + bottom - top;
            y_max += diff / 2;
            y_min -= diff / 2;
        }
    }

    // blobbox.h: TO_ROW::max_y. Access function.
    internal float max_y()
    {
        return y_max;
    }

    // blobbox.h: TO_ROW::min_y.
    internal float min_y()
    {
        return y_min;
    }

    // blobbox.h: TO_ROW::mean_y.
    internal float mean_y()
    {
        return (y_min + y_max) / 2.0f;
    }

    // blobbox.h: TO_ROW::initial_min_y.
    internal float initial_min_y()
    {
        return initial_y_min;
    }

    // blobbox.h: TO_ROW::line_m. Access to line fit.
    internal float line_m()
    {
        return m;
    }

    // blobbox.h: TO_ROW::line_c.
    internal float line_c()
    {
        return c;
    }

    // blobbox.h: TO_ROW::line_error.
    internal float line_error()
    {
        return error;
    }

    // blobbox.h: TO_ROW::parallel_c.
    internal float parallel_c()
    {
        return para_c;
    }

    // blobbox.h: TO_ROW::parallel_error.
    internal float parallel_error()
    {
        return para_error;
    }

    // blobbox.h: TO_ROW::believability. Baseline goodness.
    internal float believability()
    {
        return credibility;
    }

    // blobbox.h: TO_ROW::intercept. Real parallel_c.
    internal float intercept()
    {
        return y_origin;
    }

    // blobbox.cpp: TO_ROW::add_blob.
    // Add the blob to the end of the row.
    internal void add_blob(BLOBNBOX blob, // first blob
                           float top,     // corrected top
                           float bottom,  // of row
                           float row_size) // ideal
    {
        float allowed;                        // allowed expansion
        float available;                      // expansion
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs); // list of blobs

        it.AddToEnd(blob);
        allowed = row_size + y_min - y_max;
        if (allowed > 0)
        {
            available = top > y_max ? top - y_max : 0;
            if (bottom < y_min)
            {
                // total available
                available += y_min - bottom;
            }
            if (available > 0)
            {
                available += available; // do it gradually
                if (available < allowed)
                {
                    available = allowed;
                }
                if (bottom < y_min)
                {
                    y_min -= (y_min - bottom) * allowed / available;
                }
                if (top > y_max)
                {
                    y_max += (top - y_max) * allowed / available;
                }
            }
        }
    }

    // blobbox.cpp: TO_ROW::insert_blob.
    // Add the blob to the row in the correct position.
    internal void insert_blob(BLOBNBOX blob) // first blob
    {
        BLOBNBOX_IT it = new BLOBNBOX_IT(blobs); // list of blobs

        if (it.Empty())
        {
            it.AddBeforeThenMove(blob);
        }
        else
        {
            it.MarkCyclePt();
            while (!it.CycledList() && it.Data().bounding_box().left() <= blob.bounding_box().left())
            {
                it.Forward();
            }
            if (it.CycledList())
            {
                it.AddToEnd(blob);
            }
            else
            {
                it.AddBeforeStayPut(blob);
            }
        }
    }

    // blobbox.h: TO_ROW::blob_list. Get list.
    internal BLOBNBOX_LIST blob_list()
    {
        return blobs;
    }

    // blobbox.h: TO_ROW::set_line. Set line spec.
    internal void set_line(float new_m, // line to set
                           float new_c,
                           float new_error)
    {
        m = new_m;
        c = new_c;
        error = new_error;
    }

    // blobbox.h: TO_ROW::set_parallel_line. Set fixed gradient line.
    internal void set_parallel_line(float gradient, // page gradient
                                    float new_c,
                                    float new_error)
    {
        para_c = new_c;
        para_error = new_error;
        credibility = blobs.Length() - kErrorWeight * new_error;
        y_origin = new_c / MathF.Sqrt(1 + gradient * gradient);
        // real intercept
    }

    // blobbox.h: TO_ROW::set_limits. Set min,max.
    internal void set_limits(float new_min, // bottom and
                             float new_max) // top of row
    {
        y_min = new_min;
        y_max = new_max;
    }

    // blobbox.cpp: TO_ROW::compute_vertical_projection.
    // Compute the vertical projection of a TO_ROW from its blobs.
    internal void compute_vertical_projection() // project whole row
    {
        TBOX row_box;                      // bound of row
        BLOBNBOX blob;                     // current blob
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blob_list());

        if (blob_it.Empty())
        {
            return;
        }
        row_box = blob_it.Data().bounding_box();
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            row_box += blob_it.Data().bounding_box();
        }

        projection.set_range(row_box.left() - PROJECTION_MARGIN, row_box.right() + PROJECTION_MARGIN - 1);
        projection_left = row_box.left() - PROJECTION_MARGIN;
        projection_right = row_box.right() + PROJECTION_MARGIN;
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            blob = blob_it.Data();
            if (blob.cblob() != null)
            {
                BlobBoxFunctions.vertical_cblob_projection(blob.cblob()!, projection);
            }
        }
    }

    // blobbox.h: TO_ROW::rep_chars_marked.
    internal bool rep_chars_marked()
    {
        return num_repeated_sets_ != -1;
    }

    // blobbox.h: TO_ROW::clear_rep_chars_marked.
    internal void clear_rep_chars_marked()
    {
        num_repeated_sets_ = -1;
    }

    // blobbox.h: TO_ROW::num_repeated_sets.
    internal int num_repeated_sets()
    {
        return num_repeated_sets_;
    }

    // blobbox.h: TO_ROW::set_num_repeated_sets.
    internal void set_num_repeated_sets(int num_sets)
    {
        num_repeated_sets_ = num_sets;
    }

    // blobbox.cpp: TO_ROW::clear.
    // Zero out all scalar members.
    private void clear()
    {
        all_caps = false;
        used_dm_model = false;
        projection_left = 0;
        projection_right = 0;
        pitch_decision = PITCH_TYPE.PITCH_DUNNO;
        fixed_pitch = 0.0f;
        fp_space = 0.0f;
        fp_nonsp = 0.0f;
        pr_space = 0.0f;
        pr_nonsp = 0.0f;
        spacing = 0.0f;
        xheight = 0.0f;
        xheight_evidence = 0;
        body_size = 0.0f;
        ascrise = 0.0f;
        descdrop = 0.0f;
        min_space = 0;
        max_nonspace = 0;
        space_threshold = 0;
        kern_size = 0.0f;
        space_size = 0.0f;
        y_min = 0.0f;
        y_max = 0.0f;
        initial_y_min = 0.0f;
        m = 0.0f;
        c = 0.0f;
        error = 0.0f;
        para_c = 0.0f;
        para_error = 0.0f;
        y_origin = 0.0f;
        credibility = 0.0f;
        num_repeated_sets_ = -1;
    }
}
