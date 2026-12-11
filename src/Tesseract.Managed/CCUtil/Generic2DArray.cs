// Port of Tesseract 5.5.5 src/ccstruct/matrix.h: GENERIC_2D_ARRAY and BandTriMatrix.
//
// The array is stored column-major like upstream: the first index (Dim1, "column") is the most
// significant, Dim2 is the length of one column, and index(column, row) = column * Dim2 + row.
// Callers that treat the first index as a row (NetworkIO, WeightMatrix) use the same storage
// through Data and this[row].
//
// Ported: the constructors, copy (CopyFrom, with the padding kept), ResizeNoInit with padding,
// Resize, ResizeWithCopy, Clear, TFile DeSerialize (extension method below, for unmanaged T),
// dim1 / dim2 (Dim1, Dim2), num_elements, index, put, get, operator(), operator[] (this[row]),
// RotatingTranspose, and BandTriMatrix (index, dimension, bandwidth, AttachOnCorner).
// Not ported:
// - the constructor that takes caller-allocated memory (nothing calls it) and the move
//   constructor and move assignment (managed objects are references);
// - Serialize, SerializeClasses, DeSerializeClasses and the FILE* variants of DeSerialize
//   (training and legacy files only);
// - operator+=, operator-=, operator*=, Clip, WithinBounds, Normalize, Max, MaxAbs, SumSquares,
//   AdamUpdate and AssertFinite: only the training code calls them;
// - delete_matrix_pointers: the garbage collector owns the cells.
// Deviation kept from the first port of this file: CopyFrom also copies empty_, upstream
// operator= leaves it alone (the copy constructor starts with an empty_ of zero).

using System;
using System.Runtime.CompilerServices;
using Tesseract.CCStruct;

namespace Tesseract.CCUtil;

internal class Generic2DArray<T>
{
    private T[] data = Array.Empty<T>();
    private T empty_ = default!;
    // The number of extra elements that ResizeNoInit provided beyond the bounds of the array.
    // A copy of the array gets the same padding.
    private int pad_;
    internal int Dim1 { get; private set; }
    internal int Dim2 { get; private set; }
    internal Span<T> Data => data.AsSpan(0, Dim1 * Dim2);
    internal Span<T> this[int row]
    {
        get
        {
            // One range check of the row, one of the array (the former Data.Slice did two array checks).
            if ((uint)row >= (uint)Dim1 && Dim2 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(row));
            }
            return data.AsSpan(row * Dim2, Dim2);
        }
    }

    // The unused cell (empty_ upstream).
    internal T Empty => empty_;

    // matrix.h: size_allocated_, the total size to which the array can be expanded before a
    // realloc is needed.
    internal int SizeAllocated => data.Length;

    // matrix.h: GENERIC_2D_ARRAY::GENERIC_2D_ARRAY(). Default constructor for array allocation.
    // Use Resize to set the size.
    public Generic2DArray()
    {
    }

    // matrix.h: GENERIC_2D_ARRAY::GENERIC_2D_ARRAY(int dim1, int dim2, const T &empty).
    // Original constructor for a full rectangular matrix: allocates the memory and initializes
    // it to empty.
    public Generic2DArray(int dim1, int dim2, T empty)
    {
        empty_ = empty;
        Dim1 = dim1;
        Dim2 = dim2;
        int new_size = dim1 * dim2;
        data = new T[new_size];
        for (int i = 0; i < data.Length; ++i)
        {
            data[i] = empty_;
        }
    }

    // matrix.h: GENERIC_2D_ARRAY::GENERIC_2D_ARRAY(const GENERIC_2D_ARRAY<T> &src).
    public Generic2DArray(Generic2DArray<T> src)
    {
        // empty_ starts as zero and operator= does not copy it.
        CopyContents(src);
    }

    // matrix.h: GENERIC_2D_ARRAY::ResizeNoInit. Padding is at the end, not between columns.
    internal void ResizeNoInit(int size1, int size2, int pad = 0)
    {
        long total = (long)size1 * size2 + pad;
        if (size1 < 0 || size2 < 0 || pad < 0 || total > int.MaxValue)
        {
            return;
        }
        int new_size = (int)total;
        if (new_size > data.Length)
        {
            data = new T[new_size];
        }
        Dim1 = size1;
        Dim2 = size2;
        pad_ = pad;
        // Fill the padding data so it isn't uninitialized.
        for (int i = new_size - pad; i < new_size; ++i)
        {
            data[i] = empty_;
        }
    }

    // matrix.h: GENERIC_2D_ARRAY::Resize.
    internal void Resize(int size1, int size2, T empty)
    {
        empty_ = empty;
        ResizeNoInit(size1, size2);
        Clear();
    }

    // matrix.h: GENERIC_2D_ARRAY::ResizeWithCopy. Reallocates the array to the given size,
    // keeping old data.
    internal void ResizeWithCopy(int size1, int size2)
    {
        if (size1 != Dim1 || size2 != Dim2)
        {
            int new_size = size1 * size2;
            var new_array = new T[new_size];
            for (int col = 0; col < size1; ++col)
            {
                for (int row = 0; row < size2; ++row)
                {
                    int old_index = col * Dim2 + row;
                    int new_index = col * size2 + row;
                    if (col < Dim1 && row < Dim2)
                    {
                        new_array[new_index] = data[old_index];
                    }
                    else
                    {
                        new_array[new_index] = empty_;
                    }
                }
            }
            data = new_array;
            Dim1 = size1;
            Dim2 = size2;
            pad_ = 0;
        }
    }

    // matrix.h: GENERIC_2D_ARRAY::Clear.
    internal void Clear()
    {
        Data.Fill(empty_);
    }

    // matrix.h: GENERIC_2D_ARRAY::num_elements. Banded and triangular matrices may override.
    internal virtual int num_elements()
    {
        return Dim1 * Dim2;
    }

    // matrix.h: GENERIC_2D_ARRAY::index. Expression to select a specific location in the matrix.
    // The matrix is stored column-major, so the left-most index is the most significant.
    internal virtual int index(int column, int row)
    {
        return column * Dim2 + row;
    }

    // matrix.h: GENERIC_2D_ARRAY::put(ICOORD pos, const T &thing).
    internal void put(ICOORD pos, T thing)
    {
        data[index(pos.x(), pos.y())] = thing;
    }

    // matrix.h: GENERIC_2D_ARRAY::put(int column, int row, const T &thing).
    internal void put(int column, int row, T thing)
    {
        data[index(column, row)] = thing;
    }

    // matrix.h: GENERIC_2D_ARRAY::get(ICOORD pos).
    internal T get(ICOORD pos)
    {
        return data[index(pos.x(), pos.y())];
    }

    // matrix.h: GENERIC_2D_ARRAY::get(int column, int row).
    internal T get(int column, int row)
    {
        return data[index(column, row)];
    }

    // matrix.h: GENERIC_2D_ARRAY::operator()(int column, int row). Reference to the element at
    // the specified location.
    internal ref T this[int column, int row] => ref data[index(column, row)];

    // matrix.h: GENERIC_2D_ARRAY::operator=. Keeps the padding of src, as users of the copy may
    // rely on it in the same way as users of src (the SIMD code reading an int8_t array).
    private void CopyContents(Generic2DArray<T> src)
    {
        ResizeNoInit(src.Dim1, src.Dim2, src.pad_);
        int size = num_elements();
        if (size > 0)
        {
            Array.Copy(src.data, data, size);
        }
    }

    // matrix.h: GENERIC_2D_ARRAY::operator=.
    internal void CopyFrom(Generic2DArray<T> src)
    {
        empty_ = src.empty_;
        CopyContents(src);
    }

    // matrix.h: GENERIC_2D_ARRAY::RotatingTranspose. REGARDLESS OF THE CURRENT DIMENSIONS,
    // treats the data as a num_dims-dimensional array/tensor with dimensions given by dims
    // (ordered from most significant to least significant, the same as standard C arrays) and
    // moves src_dim to dest_dim, with the initial dest_dim and any dimensions in between
    // shifted towards the hole left by src_dim. The 2 stored matrix dimensions are simply
    // copied from *this.
    internal void RotatingTranspose(ReadOnlySpan<int> dims, int num_dims, int src_dim, int dest_dim,
                                    Generic2DArray<T> result)
    {
        int max_d = Math.Max(src_dim, dest_dim);
        int min_d = Math.Min(src_dim, dest_dim);
        // In a tensor of shape [d0, d1... min_d, ... max_d, ... dn-2, dn-1], the ends outside of
        // min_d and max_d are unaffected, with [max_d +1, dn-1] being contiguous blocks of data
        // that will move together, and [d0, min_d -1] being replicas of the transpose operation.
        // num_replicas represents the large dimensions unchanged by the operation.
        // move_size represents the small dimensions unchanged by the operation.
        // src_step represents the stride in the src between each adjacent group in the
        // destination.
        int num_replicas = 1;
        int move_size = 1;
        int src_step = 1;
        for (int d = 0; d < min_d; ++d)
        {
            num_replicas *= dims[d];
        }
        for (int d = max_d + 1; d < num_dims; ++d)
        {
            move_size *= dims[d];
        }
        for (int d = src_dim + 1; d < num_dims; ++d)
        {
            src_step *= dims[d];
        }
        if (src_dim > dest_dim)
        {
            src_step *= dims[src_dim];
        }
        // wrap_size is the size of a single replica, being the amount that is handled
        // num_replicas times.
        int wrap_size = move_size;
        for (int d = min_d; d <= max_d; ++d)
        {
            wrap_size *= dims[d];
        }
        result.ResizeNoInit(Dim1, Dim2);
        result.empty_ = empty_;
        int src = 0;
        int dest = 0;
        for (int replica = 0; replica < num_replicas; ++replica)
        {
            for (int start = 0; start < src_step; start += move_size)
            {
                for (int pos = start; pos < wrap_size; pos += src_step)
                {
                    Array.Copy(data, src + pos, result.data, dest, move_size);
                    dest += move_size;
                }
            }
            src += wrap_size;
        }
    }

    // Sets the unused cell (used by DeSerialize, which reads empty_ after the sizes).
    internal void SetEmpty(T value)
    {
        empty_ = value;
    }

    // Replaces the storage and the dimensions (used by BandTriMatrix.AttachOnCorner, which
    // swaps array_, dim1_ and dim2_ and leaves the rest alone).
    private protected void ReplaceStorage(T[] new_array, int new_dim1, int new_dim2)
    {
        data = new_array;
        Dim1 = new_dim1;
        Dim2 = new_dim2;
    }
}

/// <summary>Extension methods of Generic2DArray that need unmanaged elements.</summary>
internal static class Generic2DArrayExtensions
{
    // matrix.h: GENERIC_2D_ARRAY::DeSerialize(TFile *fp).
    internal static bool DeSerialize<T>(this Generic2DArray<T> array, TFile fp)
        where T : unmanaged
    {
        if (!DeSerializeSize(array, fp))
        {
            return false;
        }
        if (!fp.DeSerialize(out T empty))
        {
            return false;
        }
        array.SetEmpty(empty);
        return fp.DeSerialize(array.Data);
    }

    // matrix.h: GENERIC_2D_ARRAY::DeSerializeSize(TFile *fp).
    private static bool DeSerializeSize<T>(Generic2DArray<T> array, TFile fp)
        where T : unmanaged
    {
        // The dimensions are read as unsigned, so a negative value fails the bound check.
        if (!fp.DeSerialize(out uint size1))
        {
            return false;
        }
        if (!fp.DeSerialize(out uint size2))
        {
            return false;
        }
        // Arbitrarily limit the number of elements to protect against bad data.
        if (size1 > ushort.MaxValue)
        {
            return false;
        }
        if (size2 > ushort.MaxValue)
        {
            return false;
        }
        // The declared size must be backed by the bytes that remain in the stream
        // (empty_ plus the element data).
        ulong required = ((ulong)size1 * size2 + 1) * (ulong)Unsafe.SizeOf<T>();
        if (required > (ulong)fp.RemainingBytes)
        {
            return false;
        }
        array.Resize((int)size1, (int)size2, array.Empty);
        return true;
    }
}

/// <summary>
/// A generic class to store a banded triangular matrix with entries of type T. In this array,
/// the nominally square matrix is dim1_ x dim1_, and dim2_ is the number of bands, INCLUDING the
/// diagonal. The storage is thus of size dim1_ * dim2_ and index(col, row) = col * dim2_ + row -
/// col, and an ASSERT_HOST fails if row &lt; col or row - col &gt;= dim2.
/// </summary>
internal class BandTriMatrix<T> : Generic2DArray<T>
{
    // matrix.h: BandTriMatrix::BandTriMatrix. Allocates a piece of memory to hold a 2d-array of
    // the given dimension and initializes all the elements of the array to empty.
    public BandTriMatrix(int dim1, int dim2, T empty)
        : base(dim1, dim2, empty)
    {
    }

    // matrix.h: BandTriMatrix::dimension. The size of the nominally square matrix.
    internal int dimension()
    {
        return Dim1;
    }

    // matrix.h: BandTriMatrix::bandwidth. The number of bands in the matrix, INCLUDING the
    // diagonal.
    internal int bandwidth()
    {
        return Dim2;
    }

    // matrix.h: BandTriMatrix::index.
    internal override int index(int column, int row)
    {
        if (row < column)
        {
            throw new TessErrorException("BandTriMatrix.index: ASSERT_HOST(row >= column) failed.");
        }
        if (row - column >= Dim2)
        {
            throw new TessErrorException("BandTriMatrix.index: ASSERT_HOST(row - column < dim2_) failed.");
        }
        return column * Dim2 + row - column;
    }

    // matrix.h: BandTriMatrix::AttachOnCorner. Appends array2 corner-to-corner to *this, making
    // an array of dimension equal to the sum of the individual dimensions. array2 is not
    // destroyed, but is left empty, as all elements are moved to *this.
    internal void AttachOnCorner(BandTriMatrix<T> array2)
    {
        int new_dim1 = Dim1 + array2.Dim1;
        int new_dim2 = Math.Max(Dim2, array2.Dim2);
        var new_array = new T[new_dim1 * new_dim2];
        for (int col = 0; col < new_dim1; ++col)
        {
            for (int j = 0; j < new_dim2; ++j)
            {
                int new_index = col * new_dim2 + j;
                if (col < Dim1 && j < Dim2)
                {
                    new_array[new_index] = get(col, col + j);
                }
                else if (col >= Dim1 && j < array2.Dim2)
                {
                    new_array[new_index] = array2.get(col - Dim1, col - Dim1 + j);
                    // array2->put(col - dim1_, col - dim1_ + j, nullptr).
                    array2.put(col - Dim1, col - Dim1 + j, default!);
                }
                else
                {
                    new_array[new_index] = Empty;
                }
            }
        }
        ReplaceStorage(new_array, new_dim1, new_dim2);
    }
}
