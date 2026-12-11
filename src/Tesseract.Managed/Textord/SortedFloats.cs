// Port of Tesseract 5.5.5 src/textord/sortflts.h and sortflts.cpp.
//
// SORTED_FLOAT derives from ELIST's singly-linked link, not ELIST2's doubly-linked link.
// Equal values are inserted before existing equals, and remove deletes the first matching key
// encountered in value order. Heap ownership in the native implementation is replaced by GC.

using Tesseract.CCUtil;

namespace Tesseract.Textord;

/// <summary>A float sample and its retrieval key, linked into SORTED_FLOATS.</summary>
internal sealed class SORTED_FLOAT : IntrusiveForwardList<SORTED_FLOAT>.Link
{
    internal float entry;
    internal int address;

    // sortflts.h: SORTED_FLOAT::SORTED_FLOAT(float, int32_t).
    internal SORTED_FLOAT(float value, int key)
    {
        entry = value;
        address = key;
    }
}

/// <summary>Keeps samples ordered by float value and supports removal by key.</summary>
internal sealed class SORTED_FLOATS
{
    private readonly IntrusiveForwardList<SORTED_FLOAT> list = new IntrusiveForwardList<SORTED_FLOAT>();
    private readonly IntrusiveForwardList<SORTED_FLOAT>.Iterator it;

    // sortflts.h: SORTED_FLOATS::SORTED_FLOATS.
    internal SORTED_FLOATS()
    {
        it = new IntrusiveForwardList<SORTED_FLOAT>.Iterator(list);
    }

    // sortflts.cpp: SORTED_FLOATS::add.
    internal void add(float value, int key)
    {
        SORTED_FLOAT new_float = new SORTED_FLOAT(value, key);
        if (list.Empty())
        {
            it.AddAfterStayPut(new_float);
        }
        else
        {
            it.MoveToFirst();
            while (!it.AtLast() && it.Data().entry < value)
            {
                it.Forward();
            }
            if (it.Data().entry < value)
            {
                it.AddAfterStayPut(new_float);
            }
            else
            {
                it.AddBeforeStayPut(new_float);
            }
        }
    }

    // sortflts.cpp: SORTED_FLOATS::remove.
    internal void remove(int key)
    {
        if (!list.Empty())
        {
            for (it.MarkCyclePt(); !it.CycledList(); it.Forward())
            {
                if (it.Data().address == key)
                {
                    it.Extract();
                    return;
                }
            }
        }
    }

    // sortflts.cpp: SORTED_FLOATS::operator[].
    internal float this[int index]
    {
        get
        {
            it.MoveToFirst();
            // ELIST_ITERATOR::data_relative accepts int8_t in the native implementation.
            return it.DataRelative(unchecked((sbyte)index)).entry;
        }
    }

    // Equivalent to ELIST::length, used by tests and callers that need the count.
    internal int length() => list.Length();
}
