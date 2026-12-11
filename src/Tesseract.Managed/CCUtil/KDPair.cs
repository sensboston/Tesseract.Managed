// Port of Tesseract 5.5.5 src/ccutil/kdpair.h.
// KDPairDec, KDPtrPair*, KDVector and pointer recasting are not used by the LSTM build.
using System;

namespace Tesseract.CCUtil;

/// <summary>A value paired with a key used for sorting and heaps.</summary>
internal struct KDPair<TKey, TData> : IEquatable<KDPair<TKey, TData>>
    where TKey : IComparable<TKey>
{
    public TData Data;
    public TKey Key;

    // kdpair.h: KDPair::KDPair.
    public KDPair(TKey key, TData data)
    {
        Data = data;
        Key = key;
    }

    // kdpair.h: KDPair::data.
    public TData data() => Data;

    // kdpair.h: KDPair::data.
    public void data(TData value) => Data = value;

    // kdpair.h: KDPair::key.
    public TKey key() => Key;

    // kdpair.h: KDPair::key.
    public void key(TKey value) => Key = value;

    // kdpair.h: KDPair::operator==.
    public readonly bool Equals(KDPair<TKey, TData> other) => Key.CompareTo(other.Key) == 0;

    // kdpair.h: KDPair::operator==.
    public override readonly bool Equals(object? obj) => obj is KDPair<TKey, TData> other && Equals(other);

    // kdpair.h: KDPair::operator==.
    public override readonly int GetHashCode() => Key.GetHashCode();

    // kdpair.h: KDPair::operator==.
    public static bool operator ==(KDPair<TKey, TData> left, KDPair<TKey, TData> right) => left.Equals(right);

    // kdpair.h: KDPair::operator==.
    public static bool operator !=(KDPair<TKey, TData> left, KDPair<TKey, TData> right) => !left.Equals(right);
}

/// <summary>A key/data pair ordered by increasing key.</summary>
internal struct KDPairInc<TKey, TData> : IComparable<KDPairInc<TKey, TData>>, IEquatable<KDPairInc<TKey, TData>>
    where TKey : IComparable<TKey>
{
    public TData Data;
    public TKey Key;

    // kdpair.h: KDPairInc::KDPairInc.
    public KDPairInc(TKey key, TData data)
    {
        Data = data;
        Key = key;
    }

    // kdpair.h: KDPair::data.
    public TData data() => Data;

    // kdpair.h: KDPair::data.
    public void data(TData value) => Data = value;

    // kdpair.h: KDPair::key.
    public TKey key() => Key;

    // kdpair.h: KDPair::key.
    public void key(TKey value) => Key = value;

    // kdpair.h: KDPairInc::operator<.
    public readonly int CompareTo(KDPairInc<TKey, TData> other) => Key.CompareTo(other.Key);

    // kdpair.h: KDPairInc::operator<.
    public static bool operator <(KDPairInc<TKey, TData> left, KDPairInc<TKey, TData> right) => left.CompareTo(right) < 0;

    // kdpair.h: KDPairInc::operator>.
    public static bool operator >(KDPairInc<TKey, TData> left, KDPairInc<TKey, TData> right) => left.CompareTo(right) > 0;

    // kdpair.h: KDPair::operator==.
    public readonly bool Equals(KDPairInc<TKey, TData> other) => Key.CompareTo(other.Key) == 0;

    // kdpair.h: KDPair::operator==.
    public override readonly bool Equals(object? obj) => obj is KDPairInc<TKey, TData> other && Equals(other);

    // kdpair.h: KDPair::operator==.
    public override readonly int GetHashCode() => Key.GetHashCode();

    // kdpair.h: KDPair::operator==.
    public static bool operator ==(KDPairInc<TKey, TData> left, KDPairInc<TKey, TData> right) => left.Equals(right);

    // kdpair.h: KDPair::operator==.
    public static bool operator !=(KDPairInc<TKey, TData> left, KDPairInc<TKey, TData> right) => !left.Equals(right);
}
