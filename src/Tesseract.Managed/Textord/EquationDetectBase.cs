// Port of Tesseract 5.5.5 src/textord/equationdetectbase.h and equationdetectbase.cpp:
// the abstract EquationDetectBase contract.
//
// Not ported, and why:
// - The destructor: managed objects are collected.
// - RenderSpecialText: it is a debug drawing function that uses Leptonica drawing and is not part of
//   the OCR result path.
// - ColPartitionGrid and ColPartitionSet are the ported classes in ColPartitionGrid.cs and
//   ColPartitionSet.cs. The empty type shells that stood in for them until M4.10 were removed,
//   because they duplicated those types in the same namespace.

using Tesseract.CCStruct;

namespace Tesseract.Textord;

/// <summary>Base contract for equation detection (equationdetectbase.h: EquationDetectBase).</summary>
internal abstract class EquationDetectBase
{
    // equationdetectbase.h: EquationDetectBase::EquationDetectBase.
    internal EquationDetectBase()
    {
    }

    // equationdetectbase.h: EquationDetectBase::LabelSpecialText.
    // Labels the blobs to process as BSTT_NONE; other blobs should be BSTT_SKIP.
    internal abstract int LabelSpecialText(TO_BLOCK? to_block);

    // equationdetectbase.h: EquationDetectBase::FindEquationParts.
    // Finds possible equation partitions after special-text labels have been set. best_columns is
    // an existing array indexed by grid row, not an output pointer to a replacement array.
    internal abstract int FindEquationParts(ColPartitionGrid? part_grid, ColPartitionSet?[]? best_columns);
}

