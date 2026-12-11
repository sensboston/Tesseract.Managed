// Port of Tesseract 5.5.5 src/ccutil/sorthelper.h.
// SortByCount and SortByValue are not ported - upstream does not compile them and the LSTM build does not call them.
using System;
using System.Collections.Generic;

namespace Tesseract.CCUtil;

/// <summary>Counts occurrences of values and finds the most frequent value.</summary>
internal sealed class SortHelper<T> where T : IEquatable<T>
{
    internal readonly struct SortPair<TValue>
    {
        // sorthelper.h: SortHelper::SortPair.
        public SortPair(TValue value, int count)
        {
            Value = value;
            Count = count;
        }

        public TValue Value { get; }
        public int Count { get; }
    }

    private readonly List<SortPair<T>> counts;

    // sorthelper.h: SortHelper::SortHelper.
    public SortHelper(int sizeHint) => counts = new List<SortPair<T>>(sizeHint);

    // sorthelper.h: SortHelper::Add.
    public void Add(T value, int count)
    {
        for (int i = 0; i < counts.Count; ++i)
        {
            SortPair<T> item = counts[i];
            if (item.Value.Equals(value))
            {
                counts[i] = new SortPair<T>(item.Value, item.Count + count);
                return;
            }
        }
        counts.Add(new SortPair<T>(value, count));
    }

    // sorthelper.h: SortHelper::MaxCount.
    public int MaxCount(out T? maxValue)
    {
        int bestCount = -int.MaxValue;
        maxValue = default;
        foreach (SortPair<T> item in counts)
        {
            if (item.Count > bestCount)
            {
                bestCount = item.Count;
                maxValue = item.Value;
            }
        }
        return bestCount;
    }

    // sorthelper.h: SortHelper::MaxCount.
    public int MaxCount() => MaxCount(out _);
}
