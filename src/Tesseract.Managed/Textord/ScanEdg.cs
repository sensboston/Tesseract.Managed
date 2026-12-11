// Port of Tesseract 5.5.5 src/textord/scanedg.h and scanedg.cpp: edge extraction from a
// thresholded image inside a PDBLK (block_edges and its helpers make_margins, line_edges, h_edge,
// v_edge, join_edges).
//
// Not ported: free_crackedges (it only hands the free list to delete; see the notes). In 5.5.5 this file reads no parameters (the edges_* parameters
// belong to textord/edgblob.cpp, which is a later task).
//
// Notes on fidelity:
// - CRACKEDGE objects are recycled through the same free list as upstream (a pointer to the list
//   head is the class FreeCracks). The free list, the line of edges in progress and the line of
//   pixels belong to a ScanEdgScratch that the caller may keep between calls (the engine keeps one):
//   the objects that upstream hands to delete at the end of block_edges stay in the list for the
//   next block, so free_crackedges has nothing to do and is not called.
// - TDimension is int16_t: the loop variables of make_margins are short and wrap like C++.
//   Pixel colours are bytes (uint8_t) and the arithmetic on them is done as int like C++.
// - The pointer arithmetic over the line of crack edges (prevline++) is an index into the array.
// - ASSERT_HOST failures throw TessErrorException (upstream aborts the process).

using System;
using Leptonica;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using C_OUTLINE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.C_OUTLINE>.Iterator;
using ICOORDELT_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>.Iterator;
using ICOORDELT_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.ICOORDELT>;

namespace Tesseract.Textord;

/// <summary>Outline extraction from a thresholded image.</summary>
internal static class ScanEdg
{
    private const int WHITE_PIX = 1; // thresholded colours
    private const int BLACK_PIX = 0;

    // scanedg.cpp: FLIP_COLOUR. Flips between WHITE_PIX and BLACK_PIX.
    private static int FLIP_COLOUR(int pix)
    {
        return 1 - pix;
    }

    // Freelist head: the CRACKEDGE ** of upstream.
    internal sealed class FreeCracks
    {
        internal CRACKEDGE? head;
    }

    /// <summary>
    /// The memory that block_edges allocates per call upstream: the lines of edges in progress and of
    /// pixels, and the free list of CRACKEDGEs. Keeping one object between calls reuses all of it.
    /// </summary>
    internal sealed class ScanEdgScratch
    {
        internal readonly FreeCracks free_cracks = new FreeCracks();
        internal CRACKEDGE?[] ptrline = new CRACKEDGE?[0];
        internal byte[] bwline = new byte[0];
    }

    // scanedg.cpp: struct CrackPos.
    private struct CrackPos
    {
        internal FreeCracks free_cracks; // Freelist for fast allocation.
        internal int x;                  // Position of new edge.
        internal int y;
    }

    // scanedg.cpp: block_edges.
    // Extract edges from a PDBLK.
    internal static void block_edges(Image t_pix, PDBLK block, C_OUTLINE_IT outline_it)
    {
        block_edges(t_pix, block, outline_it, new ScanEdgScratch());
    }

    // scanedg.cpp: block_edges, with the memory of the previous call.
    internal static void block_edges(Image t_pix, PDBLK block, C_OUTLINE_IT outline_it, ScanEdgScratch scratch)
    {
        ICOORD bleft;  // bounding box
        ICOORD tright;
        BLOCK_LINE_IT line_it = new BLOCK_LINE_IT(block); // line iterator

        Pix pix = t_pix.Pix!;
        int width = pix.Width;
        int height = pix.Height;
        int wpl = pix.Wpl;
        // lines in progress
        if (scratch.ptrline.Length < width + 1)
        {
            scratch.ptrline = new CRACKEDGE?[width + 1];
        }
        CRACKEDGE?[] ptrline = scratch.ptrline;
        FreeCracks free_cracks = scratch.free_cracks;

        block.bounding_box(out bleft, out tright); // block box
        AssertHost(bleft.x() >= 0, "bleft.x() >= 0");
        AssertHost(bleft.y() >= 0, "bleft.y() >= 0");
        AssertHost(tright.x() <= width, "tright.x() <= width");
        AssertHost(tright.y() <= height, "tright.y() <= height");
        int block_width = tright.x() - bleft.x();
        for (int x = block_width; x >= 0; x--)
        {
            ptrline[x] = null; //  no lines in progress
        }

        if (scratch.bwline.Length < width)
        {
            scratch.bwline = new byte[width];
        }
        byte[] bwline = scratch.bwline;

        const byte margin = WHITE_PIX;

        uint[] data = pix.Data;
        for (int y = tright.y() - 1; y >= bleft.y() - 1; y--)
        {
            if (y >= bleft.y() && y < tright.y())
            {
                // Get the binary pixels from the image.
                ReadOnlySpan<uint> line = data.AsSpan(wpl * (height - 1 - y), wpl);
                // Same bytes as bwline[x] = GetDataBit(line, x + bleft.x()) ^ 1 for every x, converted a word at a
                // time (a word of white pixels is all zero bits).
                int left = bleft.x();
                int x = 0;
                for (; x < block_width && ((x + left) & 31) != 0; ++x)
                {
                    bwline[x] = (byte)(ArrayAccess.GetDataBit(line, x + left) ^ 1);
                }
                for (; x + 32 <= block_width; x += 32)
                {
                    uint word = line[(x + left) >> 5];
                    Span<byte> eight = bwline.AsSpan(x, 32);
                    if (word == 0)
                    {
                        eight.Fill(1);
                    }
                    else
                    {
                        for (int k = 0; k < eight.Length; ++k)
                        {
                            eight[k] = (byte)(((word >> (31 - k)) & 1) ^ 1);
                        }
                    }
                }
                for (; x < block_width; ++x)
                {
                    bwline[x] = (byte)(ArrayAccess.GetDataBit(line, x + left) ^ 1);
                }
                make_margins(block, line_it, bwline, margin, bleft.x(), tright.x(), (short)y);
            }
            else
            {
                Array.Fill(bwline, margin, 0, block_width);
            }
            line_edges(bleft.x(), (short)y, (short)block_width, margin, bwline, ptrline, free_cracks,
                       outline_it);
        }

        // The free list stays in the scratch for the next call: free_crackedges is not called.
    }

    // scanedg.cpp: make_margins.
    // Get an image line and set to margin non-text pixels.
    private static void make_margins(PDBLK block, BLOCK_LINE_IT line_it, byte[] pixels, byte margin,
                                     short left, short right, short y)
    {
        ICOORDELT_IT seg_it;

        if (block.poly_block() != null)
        {
            PB_LINE_IT lines = new PB_LINE_IT(block.poly_block()!);
            ICOORDELT_LIST segments = lines.get_line(y);
            if (!segments.Empty())
            {
                seg_it = new ICOORDELT_IT(segments);
                seg_it.MarkCyclePt();
                short start = seg_it.Data().x();
                short xext = seg_it.Data().y();
                for (short xindex = left; xindex < right; xindex++)
                {
                    if (xindex >= start && !seg_it.CycledList())
                    {
                        xindex = unchecked((short)(start + xext - 1));
                        seg_it.Forward();
                        start = seg_it.Data().x();
                        xext = seg_it.Data().y();
                    }
                    else
                    {
                        pixels[xindex - left] = margin;
                    }
                }
            }
            else
            {
                for (short xindex = left; xindex < right; xindex++)
                {
                    pixels[xindex - left] = margin;
                }
            }
        }
        else
        {
            short xext;  // of segment
            short start = line_it.get_line(y, out xext);
            for (short xindex = left; xindex < start; xindex++)
            {
                pixels[xindex - left] = margin;
            }
            for (int xindex = start + xext; xindex < right; xindex++)
            {
                pixels[xindex - left] = margin;
            }
        }
    }

    // scanedg.cpp: line_edges.
    // Scan a line for edges and update the edges in progress. When edges close into loops, send
    // them for approximation.
    private static void line_edges(short x, short y, short xext, int uppercolour, byte[] bwline,
                                   CRACKEDGE?[] prevline, FreeCracks free_cracks,
                                   C_OUTLINE_IT outline_it)
    {
        CrackPos pos = new CrackPos { free_cracks = free_cracks, x = x, y = y };
        int xmax;              // max x coord
        int prevcolour;        // of previous pixel
        CRACKEDGE? current;    // current h edge
        CRACKEDGE? newcurrent; // new h edge
        int prev = 0;          // index of prevline

        xmax = x + xext;          // max allowable coord
        prevcolour = uppercolour; // forced plain margin
        current = null;           // nothing yet

        // The two lines as spans of the length of the loop: the JIT drops the bounds checks of the
        // accesses by the loop counter (the loop runs for pos.x from x to xmax - 1).
        int count = xext > 0 ? xext : 0;
        ReadOnlySpan<byte> pixels = bwline.AsSpan(0, count);
        Span<CRACKEDGE?> edges = prevline.AsSpan(0, count);

        // do each pixel
        for (prev = 0; prev < pixels.Length; prev++)
        {
            int colour = pixels[prev]; // current pixel
            // edges[prev] is read once: nothing below changes it before it is assigned.
            CRACKEDGE? above = edges[prev];
            if (above == null && colour == prevcolour && colour == uppercolour)
            {
                // Nothing changes here and in the following pixels of the same colour with no edge above:
                // each of them only sets current to null (the last branch below). Skip the run.
                current = null;
                int run = prev + 1;
                while (run < pixels.Length && edges[run] == null && pixels[run] == colour)
                {
                    run++;
                }
                prev = run - 1;
                continue;
            }
            pos.x = x + prev;
            if (above != null)
            {
                // changed above
                // change colour
                uppercolour = FLIP_COLOUR(uppercolour);
                if (colour == prevcolour)
                {
                    if (colour == uppercolour)
                    {
                        // finish a line
                        join_edges(current!, above, free_cracks, outline_it);
                        current = null; // no edge now
                    }
                    else
                    {
                        // new horiz edge
                        current = h_edge(uppercolour - colour, above, ref pos);
                    }
                    edges[prev] = null; // no change this time
                }
                else
                {
                    if (colour == uppercolour)
                    {
                        edges[prev] = v_edge(colour - prevcolour, above, ref pos);
                        // 8 vs 4 connection
                    }
                    else if (colour == WHITE_PIX)
                    {
                        join_edges(current!, above, free_cracks, outline_it);
                        current = h_edge(uppercolour - colour, null, ref pos);
                        edges[prev] = v_edge(colour - prevcolour, current, ref pos);
                    }
                    else
                    {
                        newcurrent = h_edge(uppercolour - colour, above, ref pos);
                        edges[prev] = v_edge(colour - prevcolour, current, ref pos);
                        current = newcurrent; // right going h edge
                    }
                    prevcolour = colour; // remember new colour
                }
            }
            else
            {
                if (colour != prevcolour)
                {
                    current = v_edge(colour - prevcolour, current, ref pos);
                    edges[prev] = current;
                    prevcolour = colour;
                }
                if (colour != uppercolour)
                {
                    current = h_edge(uppercolour - colour, current, ref pos);
                }
                else
                {
                    current = null; // no edge now
                }
            }
        }
        pos.x = x + prev; // the value of pos.x after the loop
        if (current != null)
        {
            // out of block
            if (prevline[prev] != null)
            {
                // got one to join to?
                join_edges(current, prevline[prev]!, free_cracks, outline_it);
                prevline[prev] = null; // tidy now
            }
            else
            {
                // fake vertical
                prevline[prev] = v_edge(FLIP_COLOUR(prevcolour) - prevcolour, current, ref pos);
            }
        }
        else if (prevline[prev] != null)
        {
            // continue fake
            prevline[prev] = v_edge(FLIP_COLOUR(prevcolour) - prevcolour, prevline[prev], ref pos);
        }
    }

    // scanedg.cpp: h_edge.
    // Create a new horizontal CRACKEDGE and join it to the given edge.
    private static CRACKEDGE h_edge(int sign, CRACKEDGE? join, ref CrackPos pos)
    {
        CRACKEDGE newpt; // return value

        if (pos.free_cracks.head != null)
        {
            newpt = pos.free_cracks.head;
            pos.free_cracks.head = newpt.next; // get one fast
        }
        else
        {
            newpt = new CRACKEDGE();
        }
        newpt.pos.set_y(unchecked((short)(pos.y + 1))); // coords of pt
        newpt.stepy = 0;                                // edge is horizontal

        if (sign > 0)
        {
            newpt.pos.set_x(unchecked((short)(pos.x + 1))); // start location
            newpt.stepx = -1;
            newpt.stepdir = 0;
        }
        else
        {
            newpt.pos.set_x(unchecked((short)pos.x)); // start location
            newpt.stepx = 1;
            newpt.stepdir = 2;
        }

        if (join == null)
        {
            newpt.next = newpt; // ptrs to other ends
            newpt.prev = newpt;
        }
        else
        {
            if (newpt.pos.x() + newpt.stepx == join.pos.x() && newpt.pos.y() == join.pos.y())
            {
                newpt.prev = join.prev; // update other ends
                newpt.prev!.next = newpt;
                newpt.next = join; // join up
                join.prev = newpt;
            }
            else
            {
                newpt.next = join.next; // update other ends
                newpt.next!.prev = newpt;
                newpt.prev = join; // join up
                join.next = newpt;
            }
        }
        return newpt;
    }

    // scanedg.cpp: v_edge.
    // Create a new vertical CRACKEDGE and join it to the given edge.
    private static CRACKEDGE v_edge(int sign, CRACKEDGE? join, ref CrackPos pos)
    {
        CRACKEDGE newpt; // return value

        if (pos.free_cracks.head != null)
        {
            newpt = pos.free_cracks.head;
            pos.free_cracks.head = newpt.next; // get one fast
        }
        else
        {
            newpt = new CRACKEDGE();
        }
        newpt.pos.set_x(unchecked((short)pos.x)); // coords of pt
        newpt.stepx = 0;                          // edge is vertical

        if (sign > 0)
        {
            newpt.pos.set_y(unchecked((short)pos.y)); // start location
            newpt.stepy = 1;
            newpt.stepdir = 3;
        }
        else
        {
            newpt.pos.set_y(unchecked((short)(pos.y + 1))); // start location
            newpt.stepy = -1;
            newpt.stepdir = 1;
        }

        if (join == null)
        {
            newpt.next = newpt; // ptrs to other ends
            newpt.prev = newpt;
        }
        else
        {
            if (newpt.pos.x() == join.pos.x() && newpt.pos.y() + newpt.stepy == join.pos.y())
            {
                newpt.prev = join.prev; // update other ends
                newpt.prev!.next = newpt;
                newpt.next = join; // join up
                join.prev = newpt;
            }
            else
            {
                newpt.next = join.next; // update other ends
                newpt.next!.prev = newpt;
                newpt.prev = join; // join up
                join.next = newpt;
            }
        }
        return newpt;
    }

    // scanedg.cpp: join_edges.
    // Join 2 edges together. Send the outline for approximation when a closed loop is formed.
    private static void join_edges(CRACKEDGE edge1, CRACKEDGE edge2, FreeCracks free_cracks,
                                   C_OUTLINE_IT outline_it)
    {
        if (edge1.pos.x() + edge1.stepx != edge2.pos.x() ||
            edge1.pos.y() + edge1.stepy != edge2.pos.y())
        {
            CRACKEDGE tempedge = edge1;
            edge1 = edge2; // swap around
            edge2 = tempedge;
        }

        if (edge1.next == edge2)
        {
            // already closed
            EdgLoop.complete_edge(edge1, outline_it);
            // attach freelist to end
            edge1.prev!.next = free_cracks.head;
            free_cracks.head = edge1; // and free list
        }
        else
        {
            // update opposite ends
            edge2.prev!.next = edge1.next;
            edge1.next!.prev = edge2.prev;
            edge1.next = edge2; // make joins
            edge2.prev = edge1;
        }
    }

    // errcode.h: ASSERT_HOST.
    private static void AssertHost(bool condition, string text)
    {
        if (!condition)
        {
            throw new TessErrorException("block_edges: ASSERT_HOST(" + text + ") failed.");
        }
    }
}
