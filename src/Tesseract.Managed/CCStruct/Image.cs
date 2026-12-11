// Port of Tesseract 5.5.5 src/ccstruct/image.h and image.cpp.
// Image is a thin managed wrapper; Leptonica.Pix owns its managed pixel array.

using System;
using Leptonica;

namespace Tesseract.CCStruct;

/// <summary>Thin Tesseract image wrapper around a managed Leptonica Pix.</summary>
internal sealed class Image
{
    // image.h: Image::pix_.
    internal Pix? Pix { get; private set; }

    // image.h: Image::Image(Pix*).
    internal Image(Pix? pix)
    {
        Pix = pix;
    }

    // image.cpp: Image::clone.
    internal Image Clone()
    {
        return new Image(Pix == null ? null : Leptonica.Pix.Clone(Pix));
    }

    // image.cpp: Image::copy.
    internal Image Copy()
    {
        return new Image(Pix == null ? null : Leptonica.Pix.Copy(null, Pix));
    }

    // image.cpp: Image::destroy.
    internal void Destroy()
    {
        // Pix uses managed memory and is released by the garbage collector.
        Pix = null;
    }

    // image.cpp: Image::isZero.
    internal bool IsZero()
    {
        if (Pix == null)
        {
            return true;
        }

        uint[] data = Pix.Data;
        int count = Pix.Wpl * Pix.Height;
        for (int i = 0; i < count; i++)
        {
            if (data[i] != 0)
            {
                return false;
            }
        }

        return true;
    }
}
