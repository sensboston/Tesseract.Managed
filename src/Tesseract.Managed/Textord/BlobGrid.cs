// Port of Tesseract 5.5.5 src/textord/blobgrid.h and blobgrid.cpp: a BBGrid of BLOBNBOXes.
//
// Not ported: the destructor (the garbage collector's job).

using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOBNBOX_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>;
using BLOBNBOX_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOBNBOX>.Iterator;

namespace Tesseract.Textord;

// blobgrid.h: BlobGrid.
internal class BlobGrid : BBGrid<BLOBNBOX>
{
    // blobgrid.cpp: BlobGrid::BlobGrid(int gridsize, const ICOORD &bleft, const ICOORD &tright).
    internal BlobGrid(int gridsize, ICOORD bleft, ICOORD tright)
        : base(gridsize, bleft, tright)
    {
    }

    // blobgrid.cpp: BlobGrid::InsertBlobList.
    // Inserts all the blobs from the given list, with x and y spreading,
    // without removing from the source list, so ownership remains with the
    // source list.
    internal void InsertBlobList(BLOBNBOX_LIST blobs)
    {
        BLOBNBOX_IT blob_it = new BLOBNBOX_IT(blobs);
        for (blob_it.MarkCyclePt(); !blob_it.CycledList(); blob_it.Forward())
        {
            BLOBNBOX blob = blob_it.Data();
            if (!blob.joined_to_prev())
            {
                InsertBBox(true, true, blob);
            }
        }
    }
}
