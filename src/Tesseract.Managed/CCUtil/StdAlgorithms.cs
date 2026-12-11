// Sorting algorithms with the same observable results as a native GCC 13 / glibc 2.39 build.
//
// Tesseract uses std::sort, std::nth_element, std::stable_sort and qsort. std::sort,
// std::nth_element and qsort are not stable, and some Tesseract comparators are not a strict
// weak order, so the result depends on the exact sequence of comparisons and moves.
// Independent implementation written from a behavioral specification (the observable sequence
// of comparisons and moves); not derived from library source code.
using System;

namespace Tesseract.CCUtil;

/// <summary>
/// Strict weak ordering used by the sort algorithms: <c>Less(a, b)</c> returns true if a
/// goes before b.
/// </summary>
internal interface ILessThan<T>
{
    bool Less(T a, T b);
}

internal static class StdAlgorithms
{
    /// <summary>Sort with the element order of libstdc++ std::sort.</summary>
    public static void Sort<T, TLess>(Span<T> items, TLess less)
        where TLess : ILessThan<T>
    {
        if (items.Length == 0)
        {
            return;
        }
        IntroLoop(items, 2 * FloorLog2(items.Length), less);
        FinalInsertion(items, less);
    }

    /// <summary><see cref="Sort{T, TLess}(Span{T}, TLess)"/> with a delegate comparator.</summary>
    public static void Sort<T>(Span<T> items, Func<T, T, bool> less)
        => Sort(items, new DelegateLess<T>(less));

    /// <summary><see cref="Sort{T, TLess}(Span{T}, TLess)"/> with <see cref="IComparable{T}"/>.</summary>
    public static void Sort<T>(Span<T> items)
        where T : IComparable<T>
        => Sort(items, new ComparableLess<T>());

    /// <summary>
    /// NthElement with the element order of libstdc++ std::nth_element. The whole resulting order
    /// of <paramref name="items"/> must match, not only the element at <paramref name="nth"/>.
    /// Throws <see cref="ArgumentOutOfRangeException"/> if nth is outside [0, items.Length].
    /// </summary>
    public static void NthElement<T, TLess>(Span<T> items, int nth, TLess less)
        where TLess : ILessThan<T>
    {
        if (nth < 0 || nth > items.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(nth));
        }
        if (items.Length == 0 || nth == items.Length)
        {
            return;
        }
        IntroSelect(items, nth, 2 * FloorLog2(items.Length), 0, less);
    }

    /// <summary><see cref="NthElement{T, TLess}(Span{T}, int, TLess)"/> with a delegate comparator.</summary>
    public static void NthElement<T>(Span<T> items, int nth, Func<T, T, bool> less)
        => NthElement(items, nth, new DelegateLess<T>(less));

    /// <summary><see cref="NthElement{T, TLess}(Span{T}, int, TLess)"/> with <see cref="IComparable{T}"/>.</summary>
    public static void NthElement<T>(Span<T> items, int nth)
        where T : IComparable<T>
        => NthElement(items, nth, new ComparableLess<T>());

    /// <summary>
    /// Stable sort. Any correct stable sort gives the same result; at most one temporary buffer
    /// of the input size. Throws <see cref="ArgumentNullException"/> if less is null.
    /// </summary>
    public static void StableSort<T>(Span<T> items, Func<T, T, bool> less)
    {
        if (less == null)
        {
            throw new ArgumentNullException(nameof(less));
        }
        if (items.Length <= 1)
        {
            return;
        }
        T[] buffer = new T[items.Length];
        items.CopyTo(buffer);
        StableSortMerge(buffer.AsSpan(), items, 0, items.Length, new DelegateLess<T>(less));
    }

    /// <summary>
    /// QSort with the element order of glibc qsort. <paramref name="compare"/> returns
    /// negative, zero or positive like a C comparator. <paramref name="elementSize"/> is the size
    /// argument of the C call; it must be positive and does not change the result.
    /// Throws <see cref="ArgumentOutOfRangeException"/> if elementSize is not positive and
    /// <see cref="ArgumentNullException"/> if compare is null.
    /// </summary>
    public static void QSort<T>(Span<T> items, int elementSize, Comparison<T> compare)
    {
        if (compare == null)
        {
            throw new ArgumentNullException(nameof(compare));
        }
        if (elementSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(elementSize));
        }
        if (items.Length <= 1)
        {
            return;
        }
        T[] tmp = new T[items.Length];
        QSortRec(items, tmp, 0, items.Length, compare);
    }

    // Sort: introsort loop. Partitions [cut, last) recursively, then loops on [first, cut).
    private static void IntroLoop<T, TLess>(Span<T> items, int depth, TLess less)
        where TLess : ILessThan<T>
    {
        while (items.Length > 16)
        {
            if (depth == 0)
            {
                HeapSortRange(items, less);
                return;
            }
            depth = depth - 1;
            int cut = PartitionPivot(items, less);
            IntroLoop(items.Slice(cut), depth, less);
            items = items.Slice(0, cut);
        }
    }

    // Sort: median-of-three pivot, placed at the first position.
    private static int PartitionPivot<T, TLess>(Span<T> items, TLess less)
        where TLess : ILessThan<T>
    {
        int mid = items.Length / 2;
        MedianToFirst(items, 0, 1, mid, items.Length - 1, less);
        return UnguardedPartition(items, 1, items.Length, 0, less);
    }

    // Sort: median of elements at a, b, c, moved to result. Comparisons in spec order.
    private static void MedianToFirst<T, TLess>(Span<T> items, int result, int a, int b, int c, TLess less)
        where TLess : ILessThan<T>
    {
        if (less.Less(items[a], items[b]))
        {
            if (less.Less(items[b], items[c]))
            {
                Swap(items, result, b);
            }
            else if (less.Less(items[a], items[c]))
            {
                Swap(items, result, c);
            }
            else
            {
                Swap(items, result, a);
            }
        }
        else
        {
            if (less.Less(items[a], items[c]))
            {
                Swap(items, result, a);
            }
            else if (less.Less(items[b], items[c]))
            {
                Swap(items, result, c);
            }
            else
            {
                Swap(items, result, b);
            }
        }
    }

    // Sort: Hoare partition around items[pivot]; pivot stays at its position.
    private static int UnguardedPartition<T, TLess>(Span<T> items, int lo, int hi, int pivot, TLess less)
        where TLess : ILessThan<T>
    {
        while (true)
        {
            while (less.Less(items[lo], items[pivot]))
            {
                lo = lo + 1;
            }
            hi = hi - 1;
            while (less.Less(items[pivot], items[hi]))
            {
                hi = hi - 1;
            }
            if (!(lo < hi))
            {
                return lo;
            }
            Swap(items, lo, hi);
            lo = lo + 1;
        }
    }

    // Sort: final insertion sort over what introsort left nearly sorted.
    private static void FinalInsertion<T, TLess>(Span<T> items, TLess less)
        where TLess : ILessThan<T>
    {
        if (items.Length > 16)
        {
            Insertion(items, 0, 16, less);
            for (int i = 16; i < items.Length; i = i + 1)
            {
                UnguardedInsert(items, i, less);
            }
        }
        else
        {
            Insertion(items, 0, items.Length, less);
        }
    }

    // Sort: guarded insertion sort; items[first] acts as the sentinel minimum.
    private static void Insertion<T, TLess>(Span<T> items, int first, int last, TLess less)
        where TLess : ILessThan<T>
    {
        for (int i = first + 1; i < last; i = i + 1)
        {
            if (less.Less(items[i], items[first]))
            {
                T v = items[i];
                for (int k = i; k > first; k = k - 1)
                {
                    items[k] = items[k - 1];
                }
                items[first] = v;
            }
            else
            {
                UnguardedInsert(items, i, less);
            }
        }
    }

    // Sort: unguarded insertion of items[i] into the sorted prefix.
    private static void UnguardedInsert<T, TLess>(Span<T> items, int i, TLess less)
        where TLess : ILessThan<T>
    {
        T v = items[i];
        int j = i - 1;
        while (less.Less(v, items[j]))
        {
            items[i] = items[j];
            i = j;
            j = j - 1;
        }
        items[i] = v;
    }

    // Sort: heapsort on a range.
    private static void HeapSortRange<T, TLess>(Span<T> items, TLess less)
        where TLess : ILessThan<T>
    {
        MakeHeap(items, less);
        while (items.Length > 1)
        {
            int last = items.Length - 1;
            T v = items[last];
            items[last] = items[0];
            AdjustHeap(items.Slice(0, last), 0, v, less);
            items = items.Slice(0, last);
        }
    }

    // Heap: bottom-up heap construction.
    private static void MakeHeap<T, TLess>(Span<T> items, TLess less)
        where TLess : ILessThan<T>
    {
        int len = items.Length;
        if (len < 2)
        {
            return;
        }
        int parent = (len - 2) / 2;
        while (true)
        {
            T v = items[parent];
            AdjustHeap(items, parent, v, less);
            if (parent == 0)
            {
                return;
            }
            parent = parent - 1;
        }
    }

    // Heap: sift v down from hole; a one-element heap just receives v.
    private static void AdjustHeap<T, TLess>(Span<T> heap, int hole, T v, TLess less)
        where TLess : ILessThan<T>
    {
        int len = heap.Length;
        if (len < 2)
        {
            heap[hole] = v;
            return;
        }
        int top = hole;
        int child = hole;
        while (child < (len - 1) / 2)
        {
            child = 2 * (child + 1);
            if (less.Less(heap[child], heap[child - 1]))
            {
                child = child - 1;
            }
            heap[hole] = heap[child];
            hole = child;
        }
        if (len % 2 == 0 && child == (len - 2) / 2)
        {
            child = 2 * (child + 1);
            heap[hole] = heap[child - 1];
            hole = child - 1;
        }
        PushHeap(heap, hole, top, v, less);
    }

    // Heap: sift v up from hole to its place.
    private static void PushHeap<T, TLess>(Span<T> heap, int hole, int top, T v, TLess less)
        where TLess : ILessThan<T>
    {
        int parent = (hole - 1) / 2;
        while (hole > top && less.Less(heap[parent], v))
        {
            heap[hole] = heap[parent];
            hole = parent;
            parent = (hole - 1) / 2;
        }
        heap[hole] = v;
    }

    // NthElement: introsort-style selection loop; nth is an absolute index, offset tracks the
    // start of the current slice within the original span.
    private static void IntroSelect<T, TLess>(Span<T> items, int nth, int depth, int offset, TLess less)
        where TLess : ILessThan<T>
    {
        while (items.Length > 3)
        {
            if (depth == 0)
            {
                int middle = nth - offset + 1;
                HeapSelect(items, middle, less);
                Swap(items, 0, nth - offset);
                return;
            }
            depth = depth - 1;
            int cut = PartitionPivot(items, less);
            int cutAbs = offset + cut;
            if (cutAbs <= nth)
            {
                items = items.Slice(cut);
                offset = cutAbs;
            }
            else
            {
                items = items.Slice(0, cut);
            }
        }
        Insertion(items, 0, items.Length, less);
    }

    // NthElement: keep the middle smallest elements in a heap; the root is the answer.
    private static void HeapSelect<T, TLess>(Span<T> items, int middle, TLess less)
        where TLess : ILessThan<T>
    {
        MakeHeap(items.Slice(0, middle), less);
        for (int i = middle; i < items.Length; i = i + 1)
        {
            if (less.Less(items[i], items[0]))
            {
                PopHeap(items, middle, i, less);
            }
        }
    }

    // Heap: replace the root by items[result] and sift down; items[result] keeps the old root.
    private static void PopHeap<T, TLess>(Span<T> items, int heapLast, int result, TLess less)
        where TLess : ILessThan<T>
    {
        T v = items[result];
        items[result] = items[0];
        AdjustHeap(items.Slice(0, heapLast), 0, v, less);
    }

    private static int FloorLog2(int n)
    {
        int result = 0;
        while (n > 1)
        {
            n = n >> 1;
            result = result + 1;
        }
        return result;
    }

    // StableSort: top-down merge sort with one shared temporary buffer.
    private static void StableSortMerge<T, TLess>(Span<T> source, Span<T> dest, int lo, int hi, TLess less)
        where TLess : ILessThan<T>
    {
        int length = hi - lo;
        if (length <= 1)
        {
            if (length == 1)
            {
                dest[lo] = source[lo];
            }
            return;
        }
        int mid = lo + length / 2;
        StableSortMerge(dest, source, lo, mid, less);
        StableSortMerge(dest, source, mid, hi, less);
        int i = lo;
        int j = mid;
        int t = lo;
        while (i < mid && j < hi)
        {
            if (!less.Less(source[j], source[i]))
            {
                dest[t] = source[i];
                i = i + 1;
            }
            else
            {
                dest[t] = source[j];
                j = j + 1;
            }
            t = t + 1;
        }
        while (i < mid)
        {
            dest[t] = source[i];
            i = i + 1;
            t = t + 1;
        }
        while (j < hi)
        {
            dest[t] = source[j];
            j = j + 1;
            t = t + 1;
        }
    }

    // QSort: stable top-down merge sort from the spec; one compare per merge iteration.
    private static void QSortRec<T>(Span<T> b, T[] tmp, int lo, int hi, Comparison<T> compare)
    {
        int length = hi - lo;
        if (length <= 1)
        {
            return;
        }
        int n1 = length / 2;
        int n2 = length - n1;
        QSortRec(b, tmp, lo, lo + n1, compare);
        QSortRec(b, tmp, lo + n1, hi, compare);
        QSortMerge(b, tmp, lo, n1, n2, compare);
    }

    private static void QSortMerge<T>(Span<T> b, T[] tmp, int lo, int n1, int n2, Comparison<T> compare)
    {
        int t = 0;
        int i = 0;
        int j = n1;
        while (n1 > 0 && n2 > 0)
        {
            if (compare(b[lo + i], b[lo + j]) <= 0)
            {
                tmp[t] = b[lo + i];
                t = t + 1;
                i = i + 1;
                n1 = n1 - 1;
            }
            else
            {
                tmp[t] = b[lo + j];
                t = t + 1;
                j = j + 1;
                n2 = n2 - 1;
            }
        }
        while (n1 > 0)
        {
            tmp[t] = b[lo + i];
            t = t + 1;
            i = i + 1;
            n1 = n1 - 1;
        }
        for (int k = 0; k < t; k = k + 1)
        {
            b[lo + k] = tmp[k];
        }
    }

    private static void Swap<T>(Span<T> items, int a, int b)
    {
        T tmp = items[a];
        items[a] = items[b];
        items[b] = tmp;
    }

    // Adapter from a delegate to ILessThan.
    private readonly struct DelegateLess<T> : ILessThan<T>
    {
        private readonly Func<T, T, bool> less;

        public DelegateLess(Func<T, T, bool> less)
        {
            this.less = less ?? throw new ArgumentNullException(nameof(less));
        }

        public bool Less(T first, T second) => less(first, second);
    }

    // Adapter from IComparable to ILessThan.
    private readonly struct ComparableLess<T> : ILessThan<T> where T : IComparable<T>
    {
        public bool Less(T first, T second) => first.CompareTo(second) < 0;
    }
}
