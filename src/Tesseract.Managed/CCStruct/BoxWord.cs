// Port of Tesseract 5.5.5 src/ccstruct/boxword.h and src/ccstruct/boxword.cpp: BoxWord, an array
// of bounding boxes for an output word and the bounding box of the whole word.
//
// Not ported: the destructor (managed objects are collected).
// Everything else is ported, including the functions the corpus never executes.
//
// Notes on fidelity:
// - std::function<void(int)> is an Action<int>. The explicit copy constructor, operator= and
//   CopyFrom keep their upstream shapes (operator_assign).
// - TBOX is a struct: it is copied by value like the C++ object.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using System.Collections.Generic;
using Tesseract.CCUtil;
using C_BLOB_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_BLOB>.Iterator;

namespace Tesseract.CCStruct;

/// <summary>An array of bounding boxes for an output word and the bounding box of the word.</summary>
internal sealed class BoxWord
{
    // boxword.cpp: kBoxClipTolerance. Clip output boxes to input blob boxes for bounds that are
    // within this tolerance. Otherwise, the blob may be chopped and we have to just use the word
    // bounding box.
    private const int kBoxClipTolerance = 2;

    private TBOX bbox_;
    private uint length_;
    private List<TBOX> boxes_ = new List<TBOX>();

    // boxword.cpp: BoxWord::BoxWord().
    internal BoxWord()
    {
        bbox_ = new TBOX();
        length_ = 0;
    }

    // boxword.cpp: BoxWord::BoxWord(const BoxWord &src).
    internal BoxWord(BoxWord src)
    {
        CopyFrom(src);
    }

    // boxword.cpp: BoxWord::operator=.
    internal BoxWord operator_assign(BoxWord src)
    {
        CopyFrom(src);
        return this;
    }

    // boxword.cpp: BoxWord::CopyFrom.
    internal void CopyFrom(BoxWord src)
    {
        bbox_ = src.bbox_;
        length_ = src.length_;
        boxes_.Clear();
        boxes_.Capacity = Math.Max(boxes_.Capacity, (int)length_);
        for (uint i = 0; i < length_; ++i)
        {
            boxes_.Add(src.boxes_[(int)i]);
        }
    }

    // boxword.cpp: BoxWord::CopyFromNormalized. Factory to build a BoxWord from a TWERD using the
    // DENORMs on each blob to switch back to original image coordinates.
    internal static BoxWord CopyFromNormalized(TWERD tessword)
    {
        var boxword = new BoxWord();
        // Count the blobs.
        boxword.length_ = tessword.NumBlobs();
        // Allocate memory.
        boxword.boxes_.Capacity = (int)boxword.length_;

        for (uint b = 0; b < boxword.length_; ++b)
        {
            TBLOB tblob = tessword.blobs[(int)b]!;
            var blob_box = new TBOX();
            for (TESSLINE? outline = tblob.outlines; outline != null; outline = outline.next)
            {
                EDGEPT edgept = outline.loop!;
                // Iterate over the edges.
                do
                {
                    if (!edgept.IsHidden() || !edgept.prev!.IsHidden())
                    {
                        var pos = new ICOORD(edgept.pos.x, edgept.pos.y);
                        tblob.denorm().DenormTransform(null, edgept.pos, out TPOINT denormed);
                        pos.set_x(denormed.x);
                        pos.set_y(denormed.y);
                        var pt_box = new TBOX(pos, pos);
                        blob_box += pt_box;
                    }
                    edgept = edgept.next!;
                } while (edgept != outline.loop);
            }
            boxword.boxes_.Add(blob_box);
        }
        boxword.ComputeBoundingBox();
        return boxword;
    }

    // boxword.cpp: BoxWord::ClipToOriginalWord. Clean up the bounding boxes from the polygonal
    // approximation by expanding slightly, then clipping to the blobs from the original_word that
    // overlap. If not null, the block provides the inverse rotation.
    internal void ClipToOriginalWord(BLOCK? block, WERD original_word)
    {
        for (uint i = 0; i < length_; ++i)
        {
            TBOX box = boxes_[(int)i];
            // Expand by a single pixel, as the poly approximation error is 1 pixel.
            box = new TBOX(unchecked((short)(box.left() - 1)), unchecked((short)(box.bottom() - 1)),
                           unchecked((short)(box.right() + 1)), unchecked((short)(box.top() + 1)));
            // Now find the original box that matches.
            var original_box = new TBOX();
            var b_it = new C_BLOB_IT(original_word.cblob_list());
            for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
            {
                TBOX blob_box = b_it.Data().bounding_box();
                if (block != null)
                {
                    blob_box.rotate(block.re_rotation());
                }
                if (blob_box.major_overlap(box))
                {
                    original_box += blob_box;
                }
            }
            if (!original_box.null_box())
            {
                if (NearlyEqual(original_box.left(), box.left(), kBoxClipTolerance))
                {
                    box.set_left(original_box.left());
                }
                if (NearlyEqual(original_box.right(), box.right(), kBoxClipTolerance))
                {
                    box.set_right(original_box.right());
                }
                if (NearlyEqual(original_box.top(), box.top(), kBoxClipTolerance))
                {
                    box.set_top(original_box.top());
                }
                if (NearlyEqual(original_box.bottom(), box.bottom(), kBoxClipTolerance))
                {
                    box.set_bottom(original_box.bottom());
                }
            }
            original_box = original_word.bounding_box();
            if (block != null)
            {
                original_box.rotate(block.re_rotation());
            }
            boxes_[(int)i] = box.intersection(original_box);
        }
        ComputeBoundingBox();
    }

    // boxword.cpp: BoxWord::MergeBoxes. Merges the boxes from start to end, not including end,
    // and deletes the boxes between start and end.
    internal void MergeBoxes(uint start, uint end)
    {
        start = Helpers.ClipToRange<uint>(start, 0U, length_);
        end = Helpers.ClipToRange<uint>(end, 0U, length_);
        if (end <= start + 1)
        {
            return;
        }
        for (uint i = start + 1; i < end; ++i)
        {
            boxes_[(int)start] += boxes_[(int)i];
        }
        int shrinkage = unchecked((int)(end - 1 - start));
        length_ = unchecked((uint)(length_ - shrinkage));
        for (uint i = start + 1; i < length_; ++i)
        {
            boxes_[(int)i] = boxes_[(int)(i + shrinkage)];
        }
        boxes_.RemoveRange((int)length_, boxes_.Count - (int)length_);
    }

    // boxword.cpp: BoxWord::InsertBox. Inserts a new box before the given index. Recomputes the
    // bounding box.
    internal void InsertBox(uint index, TBOX box)
    {
        if (index < length_)
        {
            boxes_.Insert((int)index, box);
        }
        else
        {
            boxes_.Add(box);
        }
        length_ = (uint)boxes_.Count;
        ComputeBoundingBox();
    }

    // boxword.cpp: BoxWord::ChangeBox. Changes the box at the given index to the new box.
    // Recomputes the bounding box.
    internal void ChangeBox(uint index, TBOX box)
    {
        boxes_[(int)index] = box;
        ComputeBoundingBox();
    }

    // boxword.cpp: BoxWord::DeleteBox. Deletes the box with the given index, and shuffles up the
    // rest. Recomputes the bounding box.
    internal void DeleteBox(uint index)
    {
        if (!(index < length_))
        {
            throw new TessErrorException("BoxWord.DeleteBox: ASSERT_HOST(index < length_) failed.");
        }
        boxes_.RemoveAt((int)index);
        --length_;
        ComputeBoundingBox();
    }

    // boxword.cpp: BoxWord::DeleteAllBoxes. Deletes all the boxes stored in BoxWord.
    internal void DeleteAllBoxes()
    {
        length_ = 0;
        boxes_.Clear();
        bbox_ = new TBOX();
    }

    // boxword.cpp: BoxWord::ComputeBoundingBox. Computes the bounding box of the word.
    private void ComputeBoundingBox()
    {
        bbox_ = new TBOX();
        for (uint i = 0; i < length_; ++i)
        {
            bbox_ += boxes_[(int)i];
        }
    }

    // boxword.cpp: BoxWord::ProcessMatchedBlobs. This and other putatively are the same, so call
    // the callback for each blob index where the bounding boxes match.
    internal void ProcessMatchedBlobs(TWERD other, Action<int> cb)
    {
        for (uint i = 0; i < length_ && i < other.NumBlobs(); ++i)
        {
            TBOX blob_box = other.blobs[(int)i]!.bounding_box();
            if (blob_box == boxes_[(int)i])
            {
                cb((int)i);
            }
        }
    }

    // boxword.h: BoxWord::bounding_box.
    internal TBOX bounding_box()
    {
        return bbox_;
    }

    // boxword.h: BoxWord::length.
    internal uint length()
    {
        return length_;
    }

    // boxword.h: BoxWord::BlobBox.
    internal TBOX BlobBox(uint index)
    {
        return boxes_[(int)index];
    }

    // host.h: NearlyEqual<int>.
    private static bool NearlyEqual(int x, int y, int tolerance)
    {
        int diff = x - y;
        return diff <= tolerance && -diff <= tolerance;
    }
}
