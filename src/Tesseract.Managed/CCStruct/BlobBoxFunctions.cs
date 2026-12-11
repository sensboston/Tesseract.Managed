// Port of Tesseract 5.5.5 src/ccstruct/blobbox.h and blobbox.cpp, part 4: the inline free functions
// of blobbox.h (DirOtherWay, DominatesInMerge) and the free functions of blobbox.cpp
// (find_cblob_limits, find_cblob_vlimits, find_cblob_hlimits, crotate_cblob, box_next,
// box_next_pre_chopped, vertical_cblob_projection, vertical_coutline_projection).
//
// Not ported:
// - plot_blob_list: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// Everything else is ported.
//
// Notes on fidelity:
// - The float& output parameters are out parameters.
// - The UpdateRange calls compare an int16_t coordinate with a float limit: the coordinate is
//   converted to float first, as in C++.

using Tesseract.CCUtil;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using C_OUTLINE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>;

namespace Tesseract.CCStruct;

/// <summary>The free functions of blobbox.h and blobbox.cpp.</summary>
internal static class BlobBoxFunctions
{
    // blobbox.h: DirOtherWay.
    internal static BlobNeighbourDir DirOtherWay(BlobNeighbourDir dir)
    {
        return (BlobNeighbourDir)((int)dir ^ 2);
    }

    // blobbox.h: DominatesInMerge.
    // Returns true if type1 dominates type2 in a merge. Mostly determined by the
    // ordering of the enum, LEADER is weak and dominates nothing.
    // The function is anti-symmetric (t1 > t2) === !(t2 > t1), except that
    // this cannot be true if t1 == t2, so the result is undefined.
    internal static bool DominatesInMerge(BlobTextFlowType type1, BlobTextFlowType type2)
    {
        // LEADER always loses.
        if (type1 == BlobTextFlowType.BTFT_LEADER)
        {
            return false;
        }
        if (type2 == BlobTextFlowType.BTFT_LEADER)
        {
            return true;
        }
        // With those out of the way, the ordering of the enum determines the result.
        return type1 >= type2;
    }

    // blobbox.cpp: find_cblob_limits.
    // Scan the outlines of the cblob to locate the y min and max
    // between the given x limits.
    internal static void find_cblob_limits(C_BLOB blob,    // blob to search
                                           float leftx,    // x limits
                                           float rightx,
                                           FCOORD rotation, // for landscape
                                           out float ymin,  // output y limits
                                           out float ymax)
    {
        short stepindex;    // current point
        ICOORD pos;         // current coords
        ICOORD vec;         // rotated step
        C_OUTLINE outline;  // current outline
                            // outlines
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(blob.out_list());

        ymin = (float)int.MaxValue;
        ymax = (float)-int.MaxValue;
        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            outline = out_it.Data();
            pos = outline.start_pos(); // get coords
            pos.rotate(rotation);
            for (stepindex = 0; stepindex < outline.pathlength(); stepindex++)
            {
                // inside
                if (pos.x() >= leftx && pos.x() <= rightx)
                {
                    Helpers.UpdateRange((float)pos.y(), ref ymin, ref ymax);
                }
                vec = outline.step(stepindex);
                vec.rotate(rotation);
                pos += vec; // move to next
            }
        }
    }

    // blobbox.cpp: find_cblob_vlimits.
    // Scan the outlines of the cblob to locate the y min and max
    // between the given x limits.
    internal static void find_cblob_vlimits(C_BLOB blob,  // blob to search
                                            float leftx,  // x limits
                                            float rightx,
                                            out float ymin, // output y limits
                                            out float ymax)
    {
        short stepindex;    // current point
        ICOORD pos;         // current coords
        ICOORD vec;         // rotated step
        C_OUTLINE outline;  // current outline
                            // outlines
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(blob.out_list());

        ymin = (float)int.MaxValue;
        ymax = (float)-int.MaxValue;
        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            outline = out_it.Data();
            pos = outline.start_pos(); // get coords
            for (stepindex = 0; stepindex < outline.pathlength(); stepindex++)
            {
                // inside
                if (pos.x() >= leftx && pos.x() <= rightx)
                {
                    Helpers.UpdateRange((float)pos.y(), ref ymin, ref ymax);
                }
                vec = outline.step(stepindex);
                pos += vec; // move to next
            }
        }
    }

    // blobbox.cpp: find_cblob_hlimits.
    // Scan the outlines of the cblob to locate the x min and max
    // between the given y limits.
    internal static void find_cblob_hlimits(C_BLOB blob,    // blob to search
                                            float bottomy,  // y limits
                                            float topy,
                                            out float xmin, // output x limits
                                            out float xmax)
    {
        short stepindex;    // current point
        ICOORD pos;         // current coords
        ICOORD vec;         // rotated step
        C_OUTLINE outline;  // current outline
                            // outlines
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(blob.out_list());

        xmin = (float)int.MaxValue;
        xmax = (float)-int.MaxValue;
        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            outline = out_it.Data();
            pos = outline.start_pos(); // get coords
            for (stepindex = 0; stepindex < outline.pathlength(); stepindex++)
            {
                // inside
                if (pos.y() >= bottomy && pos.y() <= topy)
                {
                    Helpers.UpdateRange((float)pos.x(), ref xmin, ref xmax);
                }
                vec = outline.step(stepindex);
                pos += vec; // move to next
            }
        }
    }

    // blobbox.cpp: crotate_cblob.
    // Rotate the copy by the given vector and return a C_BLOB.
    internal static C_BLOB crotate_cblob(C_BLOB blob,     // blob to search
                                         FCOORD rotation) // for landscape
    {
        C_OUTLINE_LIST out_list = new C_OUTLINE_LIST(); // output outlines
                                                        // input outlines
        C_OUTLINE_IT in_it = new C_OUTLINE_IT(blob.out_list());
        // output outlines
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(out_list);

        for (in_it.MarkCyclePt(); !in_it.CycledList(); in_it.Forward())
        {
            out_it.AddAfterThenMove(new C_OUTLINE(in_it.Data(), rotation));
        }
        return new C_BLOB(out_list);
    }

    // blobbox.cpp: box_next.
    // Compute the bounding box of this blob with merging of x overlaps
    // but no pre-chopping.
    // Then move the iterator on to the start of the next blob.
    internal static TBOX box_next(BLOBNBOX_IT it) // iterator to blobds
    {
        BLOBNBOX blob;           // current blob
        TBOX result;             // total box

        blob = it.Data();
        result = blob.bounding_box();
        do
        {
            it.Forward();
            blob = it.Data();
            if (blob.cblob() == null)
            {
                // was pre-chopped
                result += blob.bounding_box();
            }
        }
        // until next real blob
        while (blob.cblob() == null || blob.joined_to_prev());
        return result;
    }

    // blobbox.cpp: box_next_pre_chopped.
    // Compute the bounding box of this blob with merging of x overlaps
    // but WITH pre-chopping.
    // Then move the iterator on to the start of the next pre-chopped blob.
    internal static TBOX box_next_pre_chopped(BLOBNBOX_IT it) // iterator to blobds
    {
        BLOBNBOX blob;           // current blob
        TBOX result;             // total box

        blob = it.Data();
        result = blob.bounding_box();
        do
        {
            it.Forward();
            blob = it.Data();
        }
        // until next real blob
        while (blob.joined_to_prev());
        return result;
    }

    // blobbox.cpp: vertical_cblob_projection.
    // Compute the vertical projection of a cblob from its outlines
    // and add to the given STATS.
    internal static void vertical_cblob_projection(C_BLOB blob, // blob to project
                                                   STATS stats) // output
    {
        // outlines of blob
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(blob.out_list());

        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            vertical_coutline_projection(out_it.Data(), stats);
        }
    }

    // blobbox.cpp: vertical_coutline_projection.
    // Compute the vertical projection of an outline from its outlines
    // and add to the given STATS.
    internal static void vertical_coutline_projection(C_OUTLINE outline, // outline to project
                                                      STATS stats)       // output
    {
        ICOORD pos;        // current point
        ICOORD step;       // edge step
        int length;        // of outline
        short stepindex;   // current step
        C_OUTLINE_IT out_it = new C_OUTLINE_IT(outline.child());

        pos = outline.start_pos();
        length = outline.pathlength();
        for (stepindex = 0; stepindex < length; stepindex++)
        {
            step = outline.step(stepindex);
            if (step.x() > 0)
            {
                stats.add(pos.x(), -pos.y());
            }
            else if (step.x() < 0)
            {
                stats.add(pos.x() - 1, pos.y());
            }
            pos += step;
        }

        for (out_it.MarkCyclePt(); !out_it.CycledList(); out_it.Forward())
        {
            vertical_coutline_projection(out_it.Data(), stats);
        }
    }
}
