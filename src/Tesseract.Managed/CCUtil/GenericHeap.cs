// Port of Tesseract 5.5.5 src/ccutil/genericheap.h.
using System;
using System.Collections.Generic;

namespace Tesseract.CCUtil;

/// <summary>A binary min-heap with the same hole-sifting order as upstream.</summary>
internal sealed class GenericHeap<TPair> where TPair : IComparable<TPair>
{
    private readonly List<TPair> items;

    // genericheap.h: GenericHeap::GenericHeap.
    public GenericHeap() => items = new List<TPair>();

    // genericheap.h: GenericHeap::GenericHeap(initial_size).
    public GenericHeap(int initialSize) => items = new List<TPair>(initialSize);

    // genericheap.h: GenericHeap::empty.
    public bool empty() => items.Count == 0;

    // genericheap.h: GenericHeap::size.
    public int size() => items.Count;

    // genericheap.h: GenericHeap::size_reserved.
    public int size_reserved() => items.Capacity;

    // genericheap.h: GenericHeap::clear.
    public void clear() => items.Clear();

    // genericheap.h: GenericHeap::heap.
    public List<TPair> heap() => items;

    // genericheap.h: GenericHeap::get.
    public TPair get(int index) => items[index];

    // genericheap.h: GenericHeap::Push.
    public void Push(TPair entry)
    {
        int holeIndex = items.Count;
        items.Add(entry);
        TPair pair = items[^1];
        holeIndex = SiftUp(holeIndex, pair);
        items[holeIndex] = pair;
    }

    // genericheap.h: GenericHeap::Push.
    public void Push(ref TPair entry) => Push(entry);

    // genericheap.h: GenericHeap::PeekTop.
    public TPair PeekTop() => items[0];

    // genericheap.h: GenericHeap::PeekWorst.
    public TPair PeekWorst() => items[IndexOfWorst()];

    // genericheap.h: GenericHeap::Pop.
    public bool Pop() => Pop(out _);

    // genericheap.h: GenericHeap::Pop.
    public bool Pop(out TPair entry)
    {
        int newSize = items.Count - 1;
        if (newSize < 0)
        {
            entry = default!;
            return false;
        }
        entry = items[0];
        if (newSize > 0)
        {
            TPair holePair = items[newSize];
            items.RemoveAt(newSize);
            int holeIndex = SiftDown(0, holePair);
            items[holeIndex] = holePair;
        }
        else
        {
            items.RemoveAt(newSize);
        }
        return true;
    }

    // genericheap.h: GenericHeap::PopWorst.
    public bool PopWorst() => PopWorst(out _);

    // genericheap.h: GenericHeap::PopWorst.
    public bool PopWorst(out TPair entry)
    {
        int worstIndex = IndexOfWorst();
        if (worstIndex < 0)
        {
            entry = default!;
            return false;
        }
        entry = items[worstIndex];
        int heapSize = items.Count - 1;
        if (heapSize > 0)
        {
            TPair holePair = items[heapSize];
            int holeIndex = SiftUp(worstIndex, holePair);
            items[holeIndex] = holePair;
        }
        items.RemoveAt(heapSize);
        return true;
    }

    // genericheap.h: GenericHeap::IndexOfWorst.
    public int IndexOfWorst()
    {
        int heapSize = items.Count;
        if (heapSize == 0)
        {
            return -1;
        }
        int worstIndex = heapSize - 1;
        int endParent = ParentNode(worstIndex);
        for (int i = worstIndex - 1; i > endParent; --i)
        {
            if (items[worstIndex].CompareTo(items[i]) < 0)
            {
                worstIndex = i;
            }
        }
        return worstIndex;
    }

    // genericheap.h: GenericHeap::Reshuffle.
    public void Reshuffle(int index)
    {
        TPair holePair = items[index];
        index = SiftDown(index, holePair);
        index = SiftUp(index, holePair);
        items[index] = holePair;
    }

    // genericheap.h: GenericHeap::Reshuffle, managed replacement for the native element pointer.
    public void Reshuffle(int index, TPair changedPair)
    {
        items[index] = changedPair;
        Reshuffle(index);
    }

    // genericheap.h: GenericHeap::SiftUp.
    private int SiftUp(int holeIndex, TPair pair)
    {
        while (holeIndex > 0)
        {
            int parent = ParentNode(holeIndex);
            if (pair.CompareTo(items[parent]) >= 0)
            {
                break;
            }
            items[holeIndex] = items[parent];
            holeIndex = parent;
        }
        return holeIndex;
    }

    // genericheap.h: GenericHeap::SiftDown.
    private int SiftDown(int holeIndex, TPair pair)
    {
        int heapSize = items.Count;
        int child;
        while ((child = LeftChild(holeIndex)) < heapSize)
        {
            if (child + 1 < heapSize && items[child + 1].CompareTo(items[child]) < 0)
            {
                ++child;
            }
            if (items[child].CompareTo(pair) < 0)
            {
                items[holeIndex] = items[child];
                holeIndex = child;
            }
            else
            {
                break;
            }
        }
        return holeIndex;
    }

    // genericheap.h: GenericHeap::ParentNode.
    private static int ParentNode(int index) => (index + 1) / 2 - 1;

    // genericheap.h: GenericHeap::LeftChild.
    private static int LeftChild(int index) => index * 2 + 1;
}
