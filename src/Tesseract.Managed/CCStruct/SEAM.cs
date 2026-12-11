// Port of Tesseract 5.5.5 src/ccstruct/seam.h and src/ccstruct/seam.cpp: SEAM (a chop of a blob
// made of up to three splits) and start_seam_list.
//
// Not ported:
// - SEAM::Print and SEAM::PrintSeams: tprintf debug output.
// - SEAM::Mark: ScrollView drawing, compiled out with GRAPHICS_DISABLED.
// - The delete in UndoSeam: the managed object is collected.
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - std::vector<SEAM *> and std::vector<TBLOB *> arguments are read-only lists. The members that
//   upstream keeps private are internal here (the tests read them).
// - std::array<SPLIT, 3> is an array of three SPLIT structs; the copy constructor copies them by
//   value like the default C++ copy.
// - uint8_t members (widthp_, widthn_, num_splits_) are bytes; assignments narrow like C++.

using System;
using System.Collections.Generic;

namespace Tesseract.CCStruct;

/// <summary>A chop of a blob: a location, a priority and up to three splits (seam.h: SEAM).</summary>
internal sealed class SEAM
{
    // seam.h: SEAM::kMaxNumSplits. Maximum number of splits that a SEAM can hold.
    private const byte kMaxNumSplits = 3;

    // seam.h: SEAM::priority_. Priority of this split. Lower is better.
    internal float priority_;
    // seam.h: SEAM::location_. Position of the middle of the seam.
    internal TPOINT location_;
    // A range such that all splits in *this SEAM are contained within blobs in the range
    // [index - widthn_,index + widthp_] where index is the index of this SEAM in the seams vector.
    internal byte widthp_ = 0;
    internal byte widthn_ = 0;
    // Number of splits_ that are used.
    internal byte num_splits_;
    // Set of pairs of points that are the ends of each split in the SEAM.
    internal readonly SPLIT[] splits_ = new SPLIT[kMaxNumSplits];

    // seam.h: SEAM::SEAM(float priority, const TPOINT &location). A seam with no splits.
    internal SEAM(float priority, TPOINT location)
    {
        priority_ = priority;
        location_ = location;
        num_splits_ = 0;
    }

    // seam.h: SEAM::SEAM(float priority, const TPOINT &location, const SPLIT &split). A seam with
    // a single split point.
    internal SEAM(float priority, TPOINT location, SPLIT split)
    {
        priority_ = priority;
        location_ = location;
        num_splits_ = 1;
        splits_[0] = split;
    }

    // The default C++ copy constructor.
    internal SEAM(SEAM other)
    {
        priority_ = other.priority_;
        location_ = other.location_;
        widthp_ = other.widthp_;
        widthn_ = other.widthn_;
        num_splits_ = other.num_splits_;
        for (int i = 0; i < kMaxNumSplits; ++i)
        {
            splits_[i] = other.splits_[i];
        }
    }

    // seam.h: SEAM::priority.
    internal float priority()
    {
        return priority_;
    }

    // seam.h: SEAM::set_priority.
    internal void set_priority(float priority)
    {
        priority_ = priority;
    }

    // seam.h: SEAM::HasAnySplits.
    internal bool HasAnySplits()
    {
        return num_splits_ > 0;
    }

    // seam.cpp: SEAM::bounding_box. Returns the bounding box of all the points in the seam.
    internal TBOX bounding_box()
    {
        var box = new TBOX(location_.x, location_.y, location_.x, location_.y);
        for (int s = 0; s < num_splits_; ++s)
        {
            box += splits_[s].bounding_box();
        }
        return box;
    }

    // seam.h: SEAM::CombineableWith. Returns true if other can be combined into *this.
    internal bool CombineableWith(SEAM other, int max_x_dist, float max_total_priority)
    {
        int dist = location_.x - other.location_.x;
        return -max_x_dist < dist && dist < max_x_dist &&
               num_splits_ + other.num_splits_ <= kMaxNumSplits &&
               priority_ + other.priority_ < max_total_priority && !OverlappingSplits(other) &&
               !SharesPosition(other);
    }

    // seam.h: SEAM::CombineWith. Combines other into *this. Only works if CombinableWith returned
    // true.
    internal void CombineWith(SEAM other)
    {
        priority_ += other.priority_;
        location_.AddAssign(other.location_);
        location_.DivideAssign(2);

        for (byte s = 0; s < other.num_splits_ && num_splits_ < kMaxNumSplits; ++s)
        {
            splits_[num_splits_++] = other.splits_[s];
        }
    }

    // seam.h: SEAM::ContainedByBlob. Returns true if the given blob contains all splits of *this
    // SEAM.
    internal bool ContainedByBlob(TBLOB blob)
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            if (!splits_[s].ContainedByBlob(blob))
            {
                return false;
            }
        }
        return true;
    }

    // seam.h: SEAM::UsesPoint. Returns true if the given EDGEPT is used by this SEAM, checking
    // only the EDGEPT pointer, not the coordinates.
    internal bool UsesPoint(EDGEPT point)
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            if (splits_[s].UsesPoint(point))
            {
                return true;
            }
        }
        return false;
    }

    // seam.h: SEAM::SharesPosition. Returns true if *this and other share any common point, by
    // coordinates.
    internal bool SharesPosition(SEAM other)
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            for (int t = 0; t < other.num_splits_; ++t)
            {
                if (splits_[s].SharesPosition(other.splits_[t]))
                {
                    return true;
                }
            }
        }
        return false;
    }

    // seam.h: SEAM::OverlappingSplits. Returns true if *this and other have any vertically
    // overlapping splits.
    internal bool OverlappingSplits(SEAM other)
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            TBOX split1_box = splits_[s].bounding_box();
            for (int t = 0; t < other.num_splits_; ++t)
            {
                TBOX split2_box = other.splits_[t].bounding_box();
                if (split1_box.y_overlap(split2_box))
                {
                    return true;
                }
            }
        }
        return false;
    }

    // seam.h: SEAM::Finalize (renamed: Finalize is the name of the .NET finalizer). Marks the edgepts used by the seam so the segments made by the cut
    // never get split further by another seam in the future.
    internal void FinalizeSeam()
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            splits_[s].point1!.MarkChop();
            splits_[s].point2!.MarkChop();
        }
    }

    // seam.cpp: SEAM::IsHealthy. Returns true if the splits in *this SEAM appear OK in the sense
    // that they do not cross any outlines and do not chop off any ridiculously small pieces.
    internal bool IsHealthy(TBLOB blob, int min_points, int min_area)
    {
        // TODO(rays) Try testing all the splits. Duplicating original code for now,
        // which tested only the first.
        return num_splits_ == 0 || splits_[0].IsHealthy(blob, min_points, min_area);
    }

    // seam.cpp: SEAM::PrepareToInsertSeam. Computes the widthp_/widthn_ range for all existing
    // SEAMs and for *this seam, which is about to be inserted at insert_index. Returns false if
    // any of the computations fails, as this indicates an invalid chop. widthn_/widthp_ are only
    // changed if modify is true.
    internal bool PrepareToInsertSeam(IReadOnlyList<SEAM> seams, IReadOnlyList<TBLOB?> blobs,
                                      int insert_index, bool modify)
    {
        for (int s = 0; s < insert_index; ++s)
        {
            if (!seams[s].FindBlobWidth(blobs, s, modify))
            {
                return false;
            }
        }
        if (!FindBlobWidth(blobs, insert_index, modify))
        {
            return false;
        }
        for (uint s = (uint)insert_index; s < seams.Count; ++s)
        {
            if (!seams[(int)s].FindBlobWidth(blobs, (int)s + 1, modify))
            {
                return false;
            }
        }
        return true;
    }

    // seam.cpp: SEAM::FindBlobWidth. Computes the widthp_/widthn_ range. Returns false if not all
    // the splits are accounted for. widthn_/widthp_ are only changed if modify is true.
    internal bool FindBlobWidth(IReadOnlyList<TBLOB?> blobs, int index, bool modify)
    {
        int num_found = 0;
        if (modify)
        {
            widthp_ = 0;
            widthn_ = 0;
        }
        for (int s = 0; s < num_splits_; ++s)
        {
            SPLIT split = splits_[s];
            bool found_split = split.ContainedByBlob(blobs[index]!);
            // Look right.
            for (uint b = (uint)(index + 1); !found_split && b < blobs.Count; ++b)
            {
                found_split = split.ContainedByBlob(blobs[(int)b]!);
                if (found_split && unchecked(b - (uint)index) > widthp_ && modify)
                {
                    widthp_ = unchecked((byte)(b - (uint)index));
                }
            }
            // Look left.
            for (int b = index - 1; !found_split && b >= 0; --b)
            {
                found_split = split.ContainedByBlob(blobs[b]!);
                if (found_split && index - b > widthn_ && modify)
                {
                    widthn_ = unchecked((byte)(index - b));
                }
            }
            if (found_split)
            {
                ++num_found;
            }
        }
        return num_found == num_splits_;
    }

    // seam.cpp: SEAM::ApplySeam. Splits this blob into two blobs by applying the splits included
    // in *this SEAM.
    internal void ApplySeam(bool italic_blob, TBLOB blob, TBLOB other_blob)
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            splits_[s].SplitOutlineList(blob.outlines!);
        }
        blob.ComputeBoundingBoxes();

        BlobsFunctions.divide_blobs(blob, other_blob, italic_blob, location_);

        blob.EliminateDuplicateOutlines();
        other_blob.EliminateDuplicateOutlines();

        blob.CorrectBlobOrder(other_blob);
    }

    // seam.cpp: SEAM::UndoSeam. Undoes ApplySeam by removing the seam between these two blobs.
    // Produces one blob as a result, and deletes other_blob.
    internal void UndoSeam(TBLOB blob, TBLOB other_blob)
    {
        if (blob.outlines == null)
        {
            blob.outlines = other_blob.outlines;
            other_blob.outlines = null;
        }

        TESSLINE outline = blob.outlines!;
        while (outline.next != null)
        {
            outline = outline.next;
        }
        outline.next = other_blob.outlines;
        other_blob.outlines = null;

        for (int s = 0; s < num_splits_; ++s)
        {
            splits_[s].UnsplitOutlineList(blob);
        }
        blob.ComputeBoundingBoxes();
        blob.EliminateDuplicateOutlines();
    }

    // seam.cpp: SEAM::BreakPieces. Break up the blobs in this chain so that they are all
    // independent. This operation should undo the affect of join_pieces.
    internal static void BreakPieces(IReadOnlyList<SEAM> seams, IReadOnlyList<TBLOB?> blobs,
                                     int first, int last)
    {
        for (int x = first; x < last; ++x)
        {
            seams[x].Reveal();
        }

        TESSLINE? outline = blobs[first]!.outlines;
        int next_blob = first + 1;

        while (outline != null && next_blob <= last)
        {
            if (outline.next == blobs[next_blob]!.outlines)
            {
                outline.next = null;
                outline = blobs[next_blob]!.outlines;
                ++next_blob;
            }
            else
            {
                outline = outline.next;
            }
        }
    }

    // seam.cpp: SEAM::JoinPieces. Join a group of base level pieces into a single blob that can
    // then be classified.
    internal static void JoinPieces(IReadOnlyList<SEAM> seams, IReadOnlyList<TBLOB?> blobs,
                                    int first, int last)
    {
        TESSLINE? outline = blobs[first]!.outlines;
        if (outline == null)
        {
            return;
        }

        for (int x = first; x < last; ++x)
        {
            SEAM seam = seams[x];
            if (x - seam.widthn_ >= first && x + seam.widthp_ < last)
            {
                seam.Hide();
            }
            while (outline!.next != null)
            {
                outline = outline.next;
            }
            outline.next = blobs[x + 1]!.outlines;
        }
    }

    // seam.cpp: SEAM::Hide. Hides the seam so the outlines appear not to be cut by it.
    internal void Hide()
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            splits_[s].Hide();
        }
    }

    // seam.cpp: SEAM::Reveal. Undoes hide, so the outlines are cut by the seam.
    internal void Reveal()
    {
        for (int s = 0; s < num_splits_; ++s)
        {
            splits_[s].Reveal();
        }
    }

    // seam.cpp: SEAM::FullPriority. Computes and returns, but does not set, the full priority of
    // *this SEAM. The arguments here are config parameters defined in Wordrec. Add chop_ to the
    // beginning of the name.
    internal float FullPriority(int xmin, int xmax, double overlap_knob, int centered_maxwidth,
                                double center_knob, double width_change_knob)
    {
        if (num_splits_ == 0)
        {
            return 0.0f;
        }
        for (int s = 1; s < num_splits_; ++s)
        {
            splits_[s].SplitOutline();
        }
        float full_priority = priority_ + splits_[0].FullPriority(xmin, xmax, overlap_knob,
                                                                  centered_maxwidth, center_knob,
                                                                  width_change_knob);
        for (int s = num_splits_ - 1; s >= 1; --s)
        {
            splits_[s].UnsplitOutlines();
        }
        return full_priority;
    }
}

/// <summary>The free functions of seam.h and seam.cpp.</summary>
internal static class SeamFunctions
{
    // seam.cpp: start_seam_list. Initialize a list of seams that match the original number of
    // blobs present in the starting segmentation. Each of the seams created by this routine have
    // location information only.
    internal static void start_seam_list(TWERD word, List<SEAM> seam_array)
    {
        seam_array.Clear();
        var location = new TPOINT();

        for (uint b = 1; b < word.NumBlobs(); ++b)
        {
            TBOX bbox = word.blobs[(int)b - 1]!.bounding_box();
            TBOX nbox = word.blobs[(int)b]!.bounding_box();
            location.x = unchecked((short)((bbox.right() + nbox.left()) / 2));
            location.y = unchecked((short)((bbox.bottom() + bbox.top() + nbox.bottom() + nbox.top()) / 4));
            seam_array.Add(new SEAM(0.0f, location));
        }
    }
}
