// Port of Tesseract 5.5.5 src/ccutil/unicharmap.h and unicharmap.cpp.
// A UNICHARMAP is a byte tree: each byte of a representation indexes a node,
// and the node at the end of a representation holds its id. Representations
// are UTF-8 byte strings here; a NUL byte or the end of the span ends a
// representation, as the NUL terminator does upstream. Where upstream would
// dereference a missing node (only possible when a caller skips the
// contains() check it documents), this port returns INVALID_UNICHAR_ID
// instead of crashing.

using System;
using System.Diagnostics;

namespace Tesseract.CCUtil;

/// <summary>Maps unichar representations to ids, from unicharmap.h.</summary>
internal sealed class UNICHARMAP
{
    // unicharmap.h: UNICHARMAP_NODE.
    private sealed class UNICHARMAP_NODE
    {
        // unicharmap.cpp: UNICHARMAP_NODE::UNICHARMAP_NODE.
        public UNICHARMAP_NODE()
        {
            children = null;
            id = -1;
        }

        public UNICHARMAP_NODE[]? children;
        public int id;
    }

    private UNICHARMAP_NODE[]? nodes;

    /// <summary>UNICHARMAP constructor from unicharmap.cpp: an empty map.</summary>
    public UNICHARMAP()
    {
        nodes = null;
    }

    // unicharmap.cpp: UNICHARMAP::insert.
    public void insert(ReadOnlySpan<byte> unicharRepr, int id)
    {
        var currentChar = 0;
        if (currentChar >= unicharRepr.Length || unicharRepr[currentChar] == 0)
        {
            return;
        }
        UNICHARMAP_NODE[]? currentNodes = nodes;
        UNICHARMAP_NODE? parentNode = null;
        while (true)
        {
            if (currentNodes == null)
            {
                currentNodes = new UNICHARMAP_NODE[256];
                for (var i = 0; i < 256; i++)
                {
                    currentNodes[i] = new UNICHARMAP_NODE();
                }
                if (parentNode == null)
                {
                    nodes = currentNodes;
                }
                else
                {
                    parentNode.children = currentNodes;
                }
            }
            var currentByte = unicharRepr[currentChar];
            if (currentChar + 1 >= unicharRepr.Length || unicharRepr[currentChar + 1] == 0)
            {
                currentNodes[currentByte].id = id;
                return;
            }
            parentNode = currentNodes[currentByte];
            currentNodes = parentNode.children;
            currentChar++;
        }
    }

    // unicharmap.cpp: UNICHARMAP::unichar_to_id.
    public int unichar_to_id(ReadOnlySpan<byte> unicharRepr, int length)
    {
        Debug.Assert(length > 0 && length <= UNICHAR.UNICHAR_LEN);
        var currentNodes = nodes;
        var index = 0;
        if (length <= 0 || index >= unicharRepr.Length || unicharRepr[index] == 0)
        {
            return UNICHAR.INVALID_UNICHAR_ID;
        }
        while (true)
        {
            if (currentNodes == null)
            {
                return UNICHAR.INVALID_UNICHAR_ID;
            }
            if (index + 1 >= length || index + 1 >= unicharRepr.Length || unicharRepr[index + 1] == 0)
            {
                return currentNodes[unicharRepr[index]].id;
            }
            currentNodes = currentNodes[unicharRepr[index]].children;
            index++;
        }
    }

    // unicharmap.cpp: UNICHARMAP::contains.
    public bool contains(ReadOnlySpan<byte> unicharRepr, int length)
    {
        if (unicharRepr.IsEmpty || unicharRepr[0] == 0)
        {
            return false;
        }
        if (length <= 0 || length > UNICHAR.UNICHAR_LEN)
        {
            return false;
        }
        var index = 0;
        var currentNodes = nodes;
        while (currentNodes != null && index + 1 < length && index + 1 < unicharRepr.Length && unicharRepr[index + 1] != 0)
        {
            currentNodes = currentNodes[unicharRepr[index]].children;
            index++;
        }
        return currentNodes != null && (index + 1 >= length || index + 1 >= unicharRepr.Length || unicharRepr[index + 1] == 0) && currentNodes[unicharRepr[index]].id >= 0;
    }

    // unicharmap.cpp: UNICHARMAP::minmatch.
    public int minmatch(ReadOnlySpan<byte> unicharRepr)
    {
        var currentChar = 0;
        if (currentChar >= unicharRepr.Length || unicharRepr[currentChar] == 0)
        {
            return 0;
        }
        var currentNodes = nodes;
        while (currentNodes != null && currentChar < unicharRepr.Length && unicharRepr[currentChar] != 0)
        {
            if (currentNodes[unicharRepr[currentChar]].id >= 0)
            {
                return currentChar + 1;
            }
            currentNodes = currentNodes[unicharRepr[currentChar]].children;
            currentChar++;
        }
        return 0;
    }

    // unicharmap.cpp: UNICHARMAP::clear.
    public void clear()
    {
        nodes = null;
    }
}
