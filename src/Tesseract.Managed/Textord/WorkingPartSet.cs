// Port of Tesseract 5.5.5 src/textord/workingpartset.{h,cpp} (M4.11).
//
// Not ported: nothing. The debug output of the upstream file was never present.

using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;
using BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>;
using ColPartition_IT = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>.Iterator;
using ColPartition_LIST = Tesseract.CCUtil.IntrusiveList<Tesseract.Textord.ColPartition>;
using TO_BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>.Iterator;
using TO_BLOCK_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.TO_BLOCK>;

namespace Tesseract.Textord;

// workingpartset.h: WorkingPartSet.
internal sealed class WorkingPartSet : IntrusiveForwardList<WorkingPartSet>.Link
{
    private ColPartition? column_;
    private ColPartition? latest_part_;
    private ColPartition_LIST part_set_ = new ColPartition_LIST();
    private ColPartition_IT part_it_;
    private BLOCK_LIST completed_blocks_ = new BLOCK_LIST();
    private TO_BLOCK_LIST to_blocks_ = new TO_BLOCK_LIST();

    // workingpartset.h: WorkingPartSet::WorkingPartSet(ColPartition*).
    internal WorkingPartSet(ColPartition? column)
    {
        column_ = column;
        latest_part_ = null;
        part_it_ = new ColPartition_IT(part_set_);
    }

    // workingpartset.h: WorkingPartSet::column.
    internal ColPartition? column()
    {
        return column_;
    }

    // workingpartset.h: WorkingPartSet::set_column.
    internal void set_column(ColPartition? col)
    {
        column_ = col;
    }

    // workingpartset.cpp: WorkingPartSet::AddPartition.
    internal void AddPartition(ColPartition part)
    {
        ColPartition? partner = part.SingletonPartner(true);
        if (partner != null)
        {
            AssertHost(partner.SingletonPartner(false) == part);
        }
        if (latest_part_ == null || partner == null)
        {
            part_it_.MoveToLast();
        }
        else if (latest_part_.SingletonPartner(false) != part)
        {
            for (part_it_.MoveToFirst(); !part_it_.AtLast() && part_it_.Data() != partner; part_it_.Forward())
            {
            }
        }
        part_it_.AddAfterThenMove(part);
        latest_part_ = part;
    }

    // workingpartset.cpp: WorkingPartSet::ExtractCompletedBlocks.
    internal void ExtractCompletedBlocks(ICOORD bleft, ICOORD tright, int resolution,
                                         ColPartition_LIST used_parts, BLOCK_LIST blocks,
                                         TO_BLOCK_LIST to_blocks)
    {
        MakeBlocks(bleft, tright, resolution, used_parts);
        BLOCK_IT block_it = new BLOCK_IT(blocks);
        block_it.MoveToLast();
        block_it.AddListAfter(completed_blocks_);
        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks);
        to_block_it.MoveToLast();
        to_block_it.AddListAfter(to_blocks_);
    }

    // workingpartset.cpp: WorkingPartSet::InsertCompletedBlocks.
    internal void InsertCompletedBlocks(BLOCK_LIST blocks, TO_BLOCK_LIST to_blocks)
    {
        BLOCK_IT block_it = new BLOCK_IT(completed_blocks_);
        block_it.AddListBefore(blocks);
        TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks_);
        to_block_it.AddListBefore(to_blocks);
    }

    // workingpartset.cpp: WorkingPartSet::MakeBlocks.
    private void MakeBlocks(ICOORD bleft, ICOORD tright, int resolution, ColPartition_LIST used_parts)
    {
        part_it_.MoveToFirst();
        while (!part_it_.Empty())
        {
            ColPartition_LIST block_parts = new ColPartition_LIST();
            ColPartition_IT block_it = new ColPartition_IT(block_parts);
            ColPartition? next_part = null;
            bool text_block = false;
            do
            {
                ColPartition part = part_it_.Extract()!;
                if (part.blob_type() == BlobRegionType.BRT_UNKNOWN ||
                    (part.IsTextType() && part.type() != PolyBlockType.PT_TABLE))
                {
                    text_block = true;
                }
                part.set_working_set(null);
                part_it_.Forward();
                block_it.AddAfterThenMove(part);
                next_part = part.SingletonPartner(false);
                if (part_it_.Empty() || next_part != part_it_.Data())
                {
                    next_part = null;
                }
                if (next_part == null && !part_it_.Empty())
                {
                    ColPartition next_block_part = part_it_.Data();
                    TBOX part_box = part.bounding_box();
                    TBOX next_box = next_block_part.bounding_box();
                    PolyBlockType type = part.type();
                    PolyBlockType next_type = next_block_part.type();
                    if (ColPartition.TypesSimilar(type, next_type) && !part.IsLineType() &&
                        !next_block_part.IsLineType() && next_box.bottom() <= part_box.top() &&
                        (text_block || part_box.bottom() <= next_box.top()))
                    {
                        next_part = next_block_part;
                    }
                }
            }
            while (!part_it_.Empty() && next_part != null);
            if (!text_block)
            {
                TO_BLOCK? to_block = ColPartition.MakeBlock(bleft, tright, block_parts, used_parts);
                if (to_block != null)
                {
                    TO_BLOCK_IT to_block_it = new TO_BLOCK_IT(to_blocks_);
                    to_block_it.AddToEnd(to_block);
                    BLOCK_IT completed_it = new BLOCK_IT(completed_blocks_);
                    completed_it.AddToEnd(to_block.block!);
                }
            }
            else
            {
                ColPartition.LineSpacingBlocks(bleft, tright, resolution, block_parts, used_parts,
                                               completed_blocks_, to_blocks_);
            }
        }
        part_it_.SetToList(part_set_);
        latest_part_ = null;
        AssertHost(completed_blocks_.Length() == to_blocks_.Length());
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition)
    {
        if (!condition)
        {
            throw new TessErrorException("WorkingPartSet: ASSERT_HOST failed.");
        }
    }
}
