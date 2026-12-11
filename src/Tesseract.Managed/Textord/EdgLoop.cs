// Port of Tesseract 5.5.5 src/textord/edgloop.h and edgloop.cpp: cleaning up closed crack edge
// loops and turning them into outlines.
//
// Not ported: nothing is left out. check_path_legal returns a ScrollView::Color upstream (used to
// draw the raw outline, only RED and BLUE mean "legal"); ScrollView is not ported, so the colours
// are the enum OutlineColour with the same five cases. The constant BUCKETSIZE of edgloop.h is not
// used by any ported code and is not defined here.
//
// Notes on fidelity:
// - ERRCODE::error(..., TESSLOG, ...) only logs; it goes to TessLog.TPrintf.
// - int16_t length in loop_bounding_box wraps like C++ (loops longer than 32767 are possible in
//   principle: check_path_legal has already refused loops longer than kMaxOutlineLength).

using Tesseract.CCStruct;
using Tesseract.CCUtil;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;

namespace Tesseract.Textord;

/// <summary>The ScrollView::Color values returned by check_path_legal.</summary>
internal enum OutlineColour
{
    RED,     // a normal black-inside outline
    BLUE,    // a white-inside outline
    MAGENTA, // too short
    YELLOW,  // too long
    GREEN,   // illegal
}

/// <summary>Edge loop completion.</summary>
internal static class EdgLoop
{
    private const int MINEDGELENGTH = 8; // min decent length

    // edgloop.cpp: complete_edge.
    // Complete the edge by cleaning it up.
    internal static void complete_edge(CRACKEDGE start, C_OUTLINE_IT outline_it)
    {
        OutlineColour colour; // colour to draw in
        short looplength;     // steps in loop
        ICOORD botleft;       // bounding box
        ICOORD topright;
        C_OUTLINE outline;    // new outline

        // check length etc.
        colour = check_path_legal(start);

        if (colour == OutlineColour.RED || colour == OutlineColour.BLUE)
        {
            looplength = loop_bounding_box(ref start, out botleft, out topright);
            outline = new C_OUTLINE(start, botleft, topright, looplength);
            // add to list
            outline_it.AddAfterThenMove(outline);
        }
    }

    // edgloop.cpp: check_path_legal.
    // Check that the outline is legal for length and for chaincode sum. The return value is RED
    // for a normal black-inside outline, BLUE for a white-inside outline, MAGENTA if it is too
    // short, YELLOW if it is too long, and GREEN if it is illegal.
    internal static OutlineColour check_path_legal(CRACKEDGE start)
    {
        int lastchain;       // last chain code
        int chaindiff;       // chain code diff
        int length;          // length of loop
        int chainsum;        // sum of chain diffs
        CRACKEDGE edgept;    // current point

        length = 0;
        chainsum = 0; // sum of chain codes
        edgept = start;
        lastchain = edgept.prev!.stepdir; // previous chain code
        do
        {
            length++;
            if (edgept.stepdir != lastchain)
            {
                // chain code difference
                chaindiff = edgept.stepdir - lastchain;
                if (chaindiff > 2)
                {
                    chaindiff -= 4;
                }
                else if (chaindiff < -2)
                {
                    chaindiff += 4;
                }
                chainsum += chaindiff; // sum differences
                lastchain = edgept.stepdir;
            }
            edgept = edgept.next!;
        }
        while (edgept != start && length < C_OUTLINE.kMaxOutlineLength);

        if ((chainsum != 4 && chainsum != -4) || edgept != start || length < MINEDGELENGTH)
        {
            if (edgept != start)
            {
                return OutlineColour.YELLOW;
            }
            else if (length < MINEDGELENGTH)
            {
                return OutlineColour.MAGENTA;
            }
            else
            {
                TessLog.TPrintf("check_path_legal:Illegal sum of chain codes:chainsum=" + chainsum);
                return OutlineColour.GREEN;
            }
        }
        // colour on inside
        return chainsum < 0 ? OutlineColour.BLUE : OutlineColour.RED;
    }

    // edgloop.cpp: loop_bounding_box.
    // Find the bounding box of the edge loop.
    internal static short loop_bounding_box(ref CRACKEDGE start, out ICOORD botleft, out ICOORD topright)
    {
        short length;         // length of loop
        short leftmost;       // on top row
        CRACKEDGE edgept;     // current point
        CRACKEDGE realstart;  // topleft start

        edgept = start;
        realstart = start;
        botleft = topright = new ICOORD(edgept.pos.x(), edgept.pos.y());
        leftmost = edgept.pos.x();
        length = 0; // count length
        do
        {
            edgept = edgept.next!;
            if (edgept.pos.x() < botleft.x())
            {
                // get bounding box
                botleft.set_x(edgept.pos.x());
            }
            else if (edgept.pos.x() > topright.x())
            {
                topright.set_x(edgept.pos.x());
            }
            if (edgept.pos.y() < botleft.y())
            {
                // get bounding box
                botleft.set_y(edgept.pos.y());
            }
            else if (edgept.pos.y() > topright.y())
            {
                realstart = edgept;
                leftmost = edgept.pos.x();
                topright.set_y(edgept.pos.y());
            }
            else if (edgept.pos.y() == topright.y() && edgept.pos.x() < leftmost)
            {
                // leftmost on line
                leftmost = edgept.pos.x();
                realstart = edgept;
            }
            length++; // count elements
        }
        while (edgept != start);
        start = realstart; // shift it to topleft
        return length;
    }
}
