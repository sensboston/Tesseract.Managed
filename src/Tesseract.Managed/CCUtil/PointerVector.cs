// Port of the PointerVector subset of Tesseract 5.5.5 src/ccutil/genericvector.h.
// GenericVector serialization, callbacks, raw storage, and non-pointer sorting are not
// needed by the LSTM PointerVector call sites (ccmain/control.cpp and linerec.cpp).
using System;
using System.Collections;
using System.Collections.Generic;

namespace Tesseract.CCUtil;

/// <summary>An ordered vector of object references with PointerVector's removal semantics.</summary>
internal sealed class PointerVector<T> : IReadOnlyList<T?> where T : class
{
    private readonly List<T?> items;

    // genericvector.h: PointerVector::PointerVector.
    public PointerVector() => items = new List<T?>();

    // genericvector.h: PointerVector::PointerVector(size).
    public PointerVector(int size) => items = new List<T?>(size);

    // genericvector.h: GenericVector::size.
    public int size() => items.Count;

    // genericvector.h: GenericVector::empty.
    public bool empty() => items.Count == 0;

    // genericvector.h: GenericVector::operator[].
    public T? this[int index]
    {
        get => items[index];
        set => items[index] = value;
    }

    // genericvector.h: GenericVector::back.
    public T? back() => items[^1];

    // genericvector.h: GenericVector::reserve.
    public void reserve(int size) => items.EnsureCapacity(size);

    // genericvector.h: GenericVector::push_back.
    public int push_back(T? item)
    {
        int index = items.Count;
        items.Add(item);
        return index;
    }

    // genericvector.h: GenericVector::insert.
    public void insert(T? item, int index) => items.Insert(index, item);

    // genericvector.h: PointerVector::remove.
    public void remove(int index) => items.RemoveAt(index);

    // genericvector.h: PointerVector::truncate.
    public void truncate(int size)
    {
        if (size < items.Count)
        {
            items.RemoveRange(size, items.Count - size);
        }
    }

    // genericvector.h: PointerVector::clear.
    public void clear() => items.Clear();

    // genericvector.h: GenericVector::pop_back.
    public T? pop_back()
    {
        T? item = items[^1];
        items.RemoveAt(items.Count - 1);
        return item;
    }

    // genericvector.h: GenericVector::get_index.
    public int get_index(T? item) => items.FindIndex(value => EqualityComparer<T?>.Default.Equals(value, item));

    // genericvector.h: GenericVector::reverse.
    public void reverse() => items.Reverse();

    // genericvector.h: GenericVector::size.
    public int Count => items.Count;

    // genericvector.h: GenericVector::begin/end, managed enumeration.
    public IEnumerator<T?> GetEnumerator() => items.GetEnumerator();

    // genericvector.h: GenericVector::begin/end, managed enumeration.
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
