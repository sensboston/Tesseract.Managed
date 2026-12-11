// Port of Tesseract 5.5.5 src/ccstruct/matrix.h and src/ccstruct/matrix.cpp: MATRIX (the ratings
// matrix, a BandTriMatrix of BLOB_CHOICE_LIST), MATRIX_COORD and MatrixCoordPair. GENERIC_2D_ARRAY
// and BandTriMatrix are in CCUtil/Generic2DArray.cs.
//
// Not ported:
// - MATRIX::print: debug printing only.
// - The destructor of MATRIX and the "delete this" of ConsumeAndMakeBigger: the garbage collector
//   owns the old matrix. The lists of the cells are not deleted upstream either (the destructor
//   is the default one), they move to the new matrix.
// - MATRIX_COORD::Delete (a C callback for the heap) and the destructor.
// MatrixCoordPair is KDPairInc<float, MATRIX_COORD>; write the generic type where it is needed.
//
// Notes on fidelity:
// - MATRIX_COORD is a struct like the C++ struct, which is copied by value.
// - NOT_CLASSIFIED is a null cell.

using System;
using Tesseract.CCUtil;
using BLOB_CHOICE_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>.Iterator;
using BLOB_CHOICE_LIST = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOB_CHOICE>;

namespace Tesseract.CCStruct;

/// <summary>The ratings matrix: a banded triangular matrix of lists of BLOB_CHOICEs (matrix.h).</summary>
internal sealed class MATRIX : BandTriMatrix<BLOB_CHOICE_LIST?>
{
    // matrix.h: MATRIX::MATRIX. The empty cell is NOT_CLASSIFIED, a null list.
    internal MATRIX(int dimension, int bandwidth)
        : base(dimension, bandwidth, null)
    {
    }

    // matrix.cpp: MATRIX::Classified. Returns true if there are any real classification results.
    internal bool Classified(int col, int row)
    {
        BLOB_CHOICE_LIST? cell = get(col, row);
        if (cell == null)
        {
            return false;
        }
        var b_it = new BLOB_CHOICE_IT(cell);
        for (b_it.MarkCyclePt(); !b_it.CycledList(); b_it.Forward())
        {
            BLOB_CHOICE choice = b_it.Data();
            if (choice.IsClassified())
            {
                return true;
            }
        }
        return false;
    }

    // matrix.cpp: MATRIX::IncreaseBandSize. Expands the existing matrix in-place to make the band
    // wider, without losing any existing data.
    internal void IncreaseBandSize(int bandwidth)
    {
        ResizeWithCopy(dimension(), bandwidth);
    }

    // matrix.cpp: MATRIX::ConsumeAndMakeBigger. Returns a bigger MATRIX with a new column and row
    // in the matrix in order to split the blob at the given (ind,ind) diagonal location. Entries
    // are relocated to the new MATRIX using the transformation defined by
    // MATRIX_COORD::MapForSplit. Transfers the pointer data to the new MATRIX; *this must not be
    // used afterwards.
    internal MATRIX ConsumeAndMakeBigger(int ind)
    {
        int dim = dimension();
        int band_width = bandwidth();
        // Check to see if bandwidth needs expanding.
        for (int col = ind; col >= 0 && col > ind - band_width; --col)
        {
            if (!ReferenceEquals(Data[col * band_width + band_width - 1], Empty))
            {
                ++band_width;
                break;
            }
        }
        var result = new MATRIX(dim + 1, band_width);

        for (int col = 0; col < dim; ++col)
        {
            for (int row = col; row < dim && row < col + bandwidth(); ++row)
            {
                var coord = new MATRIX_COORD(col, row);
                coord.MapForSplit(ind);
                BLOB_CHOICE_LIST? choices = get(col, row);
                if (choices != null)
                {
                    // Correct matrix location on each choice.
                    var bc_it = new BLOB_CHOICE_IT(choices);
                    for (bc_it.MarkCyclePt(); !bc_it.CycledList(); bc_it.Forward())
                    {
                        BLOB_CHOICE choice = bc_it.Data();
                        choice.set_matrix_cell(coord.col, coord.row);
                    }
                    if (!coord.Valid(result))
                    {
                        throw new TessErrorException("MATRIX.ConsumeAndMakeBigger: ASSERT_HOST(coord.Valid(*result)) failed.");
                    }
                    result.put(coord.col, coord.row, choices);
                }
            }
        }
        return result;
    }

    // matrix.cpp: MATRIX::DeepCopy. Makes and returns a deep copy of *this, including all the
    // BLOB_CHOICEs on the lists, but not any LanguageModelState that may be attached to the
    // BLOB_CHOICEs.
    internal MATRIX DeepCopy()
    {
        int dim = dimension();
        int band_width = bandwidth();
        var result = new MATRIX(dim, band_width);
        for (int col = 0; col < dim; ++col)
        {
            for (int row = col; row < dim && row < col + band_width; ++row)
            {
                BLOB_CHOICE_LIST? choices = get(col, row);
                if (choices != null)
                {
                    var copy_choices = new BLOB_CHOICE_LIST();
                    copy_choices.DeepCopy(choices, BLOB_CHOICE.deep_copy);
                    result.put(col, row, copy_choices);
                }
            }
        }
        return result;
    }
}

/// <summary>A column and a row of the ratings matrix (matrix.h: MATRIX_COORD).</summary>
internal struct MATRIX_COORD
{
    internal int col;
    internal int row;

    // matrix.h: MATRIX_COORD::MATRIX_COORD(int c, int r).
    internal MATRIX_COORD(int c, int r)
    {
        col = c;
        row = r;
    }

    // matrix.h: MATRIX_COORD::Valid.
    internal readonly bool Valid(MATRIX m)
    {
        return 0 <= col && col < m.dimension() && col <= row && row < col + m.bandwidth() &&
               row < m.dimension();
    }

    // matrix.h: MATRIX_COORD::MapForSplit. Remaps the col,row pair to split the blob at the given
    // (ind,ind) diagonal location. Entries at (i,j) for i in [0,ind] and j in [ind,dim) move to
    // (i,j+1), making a new row at ind. Entries at (i,j) for i in [ind+1,dim) and j in [i,dim)
    // move to (i+i,j+1), making a new column at ind+1.
    internal void MapForSplit(int ind)
    {
        if (row < col)
        {
            throw new TessErrorException("MATRIX_COORD.MapForSplit: ASSERT_HOST(row >= col) failed.");
        }
        if (col > ind)
        {
            ++col;
        }
        if (row >= ind)
        {
            ++row;
        }
        if (row < col)
        {
            throw new TessErrorException("MATRIX_COORD.MapForSplit: ASSERT_HOST(row >= col) failed.");
        }
    }
}
