// Port of Tesseract 5.5.5 src/ccstruct/crakedge.h.
//
// Not ported: nothing, the header has only the CRACKEDGE record. Upstream allocates these from a
// free list in textord/scanedg.cpp; the managed port keeps that free list (see ScanEdg).

namespace Tesseract.CCStruct;

/// <summary>One edge of a crack (pixel boundary) chain.</summary>
internal sealed class CRACKEDGE
{
    internal ICOORD pos;        // position of crack
    internal sbyte stepx;       // edge step
    internal sbyte stepy;
    internal sbyte stepdir;     // chaincode
    internal CRACKEDGE? prev;   // previous point
    internal CRACKEDGE? next;   // next point

    // crakedge.h: CRACKEDGE::CRACKEDGE.
    internal CRACKEDGE()
    {
    }
}
