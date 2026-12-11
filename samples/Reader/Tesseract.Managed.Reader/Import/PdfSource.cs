using System;
using System.IO;
using System.Linq;
using Leptonica;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Tesseract.Managed.Reader.Import;

/// <summary>
/// A scanned PDF: the page images are taken out of the file with PdfPig (a scanned book has one image per page). Nothing is
/// rendered, so a page that has text and vector graphics but no image cannot be shown; the app says so.
/// </summary>
public sealed class PdfSource : IPageSource
{
    private readonly PdfDocument document_;
    private readonly object lock_ = new();

    public PdfSource(string path)
    {
        try
        {
            document_ = PdfDocument.Open(path);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new ImportException($"Cannot open the PDF {Path.GetFileName(path)}: {e.Message}", e);
        }
        Name = Path.GetFileNameWithoutExtension(path);
    }

    public string Name { get; }

    public string Description => $"PDF, {PageCount} pages";

    public int PageCount => document_.NumberOfPages;

    public Pix GetPage(int index)
    {
        // PdfPig documents are not thread safe; the images are decoded one at a time.
        lock (lock_)
        {
            Page page = document_.GetPage(index + 1);
            IPdfImage? best = null;
            foreach (IPdfImage image in page.GetImages())
            {
                if (best == null || (long)image.WidthInSamples * image.HeightInSamples >
                                    (long)best.WidthInSamples * best.HeightInSamples)
                {
                    best = image;
                }
            }
            if (best == null)
            {
                throw new ImportException($"Page {index + 1} of the PDF has no image (the page is text or vector graphics; " +
                                          "this sample does not render PDF pages).");
            }
            Pix pix = PdfImageDecoder.Decode(best, index + 1);
            // The resolution is not stored in a PDF image; it follows from the size the image has on the page.
            double inches = best.BoundingBox.Width / 72.0;
            if (inches > 0.5)
            {
                int dpi = (int)Math.Round(best.WidthInSamples / inches);
                if (dpi is >= 70 and <= 1200)
                {
                    pix.XRes = dpi;
                    pix.YRes = dpi;
                }
            }
            return pix;
        }
    }

    public void Dispose()
    {
        document_.Dispose();
    }
}

/// <summary>Turns the image of a PDF page into a Leptonica image: JPEG as it is, other kinds by their decoded samples.</summary>
public static class PdfImageDecoder
{
    public static Pix Decode(IPdfImage image, int pageNumber)
    {
        // JPEG (and JPEG 2000) images are stored whole; PdfPig leaves them encoded.
        if (image.TryGetBytesAsMemory(out Memory<byte> decoded) && IsEncodedImage(decoded.Span))
        {
            return Pix.ReadMem(decoded.Span);
        }
        if (IsEncodedImage(image.RawMemory.Span))
        {
            return Pix.ReadMem(image.RawMemory.Span);
        }
        // Flate, CCITT, JBIG2 and so on: PdfPig converts the supported kinds to PNG.
        if (image.TryGetPng(out byte[]? png) && png != null)
        {
            return Pix.ReadMem(png);
        }
        // The rest: raw samples of a one bit or eight bit grey image.
        if (decoded.Length > 0 && image.BitsPerComponent is 1 or 8)
        {
            return FromSamples(image, decoded.Span);
        }
        throw new ImportException($"Page {pageNumber} of the PDF has an image in a format this sample cannot read.");
    }

    private static bool IsEncodedImage(ReadOnlySpan<byte> data)
    {
        bool jpeg = data.Length > 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
        bool jp2 = data.Length > 12 && data[4] == 'j' && data[5] == 'P' && data[6] == ' ' && data[7] == ' ';
        return jpeg || jp2;
    }

    // Grey samples to a Leptonica image. A one bit sample of 0 is black unless the image says otherwise.
    private static Pix FromSamples(IPdfImage image, ReadOnlySpan<byte> samples)
    {
        int width = image.WidthInSamples;
        int height = image.HeightInSamples;
        int depth = image.BitsPerComponent;
        int rowBytes = (width * depth + 7) / 8;
        if (samples.Length < rowBytes * height)
        {
            throw new ImportException("The image data of the PDF page is too short.");
        }
        bool invert = image.Decode.Count >= 2 && image.Decode[0] > image.Decode[1];
        Pix pix = Pix.Create(width, height, depth);
        uint[] data = pix.Data;
        int wpl = pix.Wpl;
        for (int y = 0; y < height; y++)
        {
            for (int b = 0; b < rowBytes; b++)
            {
                byte v = samples[y * rowBytes + b];
                if (depth == 1)
                {
                    // Leptonica: 1 is black. A PDF grey sample of 0 is black.
                    v = invert ? v : (byte)~v;
                }
                else if (invert)
                {
                    v = (byte)~v;
                }
                data[y * wpl + b / 4] |= (uint)v << (24 - 8 * (b % 4));
            }
        }
        return pix;
    }
}
