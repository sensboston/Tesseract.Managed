using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Leptonica;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// Shows a Leptonica image in Avalonia without encoding it: the pixels are copied straight into a
/// WriteableBitmap. The same approach works for any UI or graphics library that accepts raw BGRA
/// pixels (SkiaSharp, WPF WriteableBitmap, System.Drawing, ImageSharp).
/// </summary>
public static class PixBitmap
{
    public static WriteableBitmap ToBitmap(Pix pix)
    {
        // A grey page (the most common scan) is copied as it is; any other depth (1, 2, 4, 16 bpp, colormapped) goes
        // through 32 bpp RGB.
        bool grey = pix.Depth == 8 && pix.Colormap == null;
        Pix source = grey || pix.Depth == 32 ? pix : pix.ConvertTo32();
        int w = source.Width, h = source.Height, wpl = source.Wpl;
        uint[] data = source.Data;

        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer fb = bitmap.Lock();
        IntPtr address = fb.Address;
        int rowBytes = fb.RowBytes;
        // Rows in parallel when there are free cores; the calling thread takes part, so a busy pool only makes it serial.
        Parallel.For(0, h, () => new int[w], (y, _, row) =>
        {
            int line = y * wpl;
            if (grey)
            {
                for (int x = 0; x < w; x++)
                {
                    // Leptonica keeps the first pixel of a 32-bit word in its high byte.
                    uint v = (data[line + (x >> 2)] >> ((3 - (x & 3)) * 8)) & 0xFF;
                    row[x] = unchecked((int)(0xFF000000u | (v << 16) | (v << 8) | v));
                }
            }
            else
            {
                for (int x = 0; x < w; x++)
                {
                    // A Leptonica RGB pixel is the word 0xRRGGBBAA; BGRA8888 in memory on a
                    // little-endian machine is the word 0xAARRGGBB.
                    uint p = data[line + x];
                    row[x] = unchecked((int)(0xFF000000u | (p >> 8)));
                }
            }
            Marshal.Copy(row, 0, address + y * rowBytes, w);
            return row;
        }, _ => { });
        return bitmap;
    }
}
