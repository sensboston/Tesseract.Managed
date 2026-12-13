using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Leptonica;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Filters.Jbig2.PdfboxJbig2;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.Tokens;

namespace Tesseract.Managed.Reader.Import;

/// <summary>
/// A scanned PDF: the page images are taken out of the file with PdfPig. Nothing is rendered, so a page that has text and
/// vector graphics but no image cannot be shown; the app says so.
/// </summary>
/// <remarks>
/// Most scanned books have one image per page. Books made by archive tools are often split in layers instead: a blurry
/// colour background and the text as a sharp black and white mask over a colour image (the "mixed raster" way). Such a
/// page is put together again from all its images, each scaled to its place on the page and painted through its mask.
/// </remarks>
public sealed class PdfSource : IPageSource
{
    // The page is put together at the resolution of its sharpest image, but not finer than this.
    private const double MaxComposeDpi = 600;

    private readonly PdfDocument document_;
    private readonly object lock_ = new();

    public PdfSource(string path)
    {
        try
        {
            document_ = PdfDocument.Open(path, new ParsingOptions { FilterProvider = Jbig2FilterProvider.Instance });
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

    public Pix GetPage(int index) => Read(index, 0);

    // A thumbnail: the page put together at a low resolution, its JPEG images decoded at 1/2 to 1/8 of their size (much
    // faster for big colour scans).
    public Pix GetThumbnail(int index, int width) => Read(index, width);

    // width: 0 for the page itself, else the width the page needs for a thumbnail.
    private Pix Read(int index, int width)
    {
        // PdfPig documents are not thread safe; the images are decoded one at a time.
        lock (lock_)
        {
            Page page = document_.GetPage(index + 1);
            List<IPdfImage> images = page.GetImages().Where(i => !i.IsImageMask).ToList();
            if (images.Count == 0)
            {
                throw new ImportException($"Page {index + 1} of the PDF has no image (the page is text or vector graphics; " +
                                          "this sample does not render PDF pages).");
            }
            if (images.Count == 1 && images[0].MaskImage == null)
            {
                IPdfImage image = images[0];
                Pix pix = PdfImageDecoder.Decode(image, index + 1, width > 0 ? Reduction(image.WidthInSamples, width) : 1);
                // The resolution is not stored in a PDF image; it follows from the size the image has on the page.
                double inches = image.BoundingBox.Width / 72.0;
                if (inches > 0.5)
                {
                    SetDpi(pix, image.WidthInSamples / inches);
                }
                return pix;
            }
            return Compose(page, images, index + 1, width);
        }
    }

    // The JPEG reduction (1, 2, 4 or 8) that still leaves at least the width.
    private static int Reduction(int samples, int width)
    {
        int reduction = 8;
        while (reduction > 1 && samples / reduction < width)
        {
            reduction /= 2;
        }
        return reduction;
    }

    public void Dispose()
    {
        document_.Dispose();
    }

    // Paints the images on a white page in the order the PDF draws them. An image with a mask is painted only where the
    // mask lets it through.
    private static Pix Compose(Page page, List<IPdfImage> images, int pageNumber, int width = 0)
    {
        double dpi = 0;
        foreach (IPdfImage image in images)
        {
            double inches = image.BoundingBox.Width / 72.0;
            if (inches > 0)
            {
                int samples = Math.Max(image.WidthInSamples, image.MaskImage?.WidthInSamples ?? 0);
                dpi = Math.Max(dpi, samples / inches);
            }
        }
        dpi = Math.Clamp(dpi, 70, MaxComposeDpi);
        PdfRectangle box = page.CropBox.Bounds;
        if (width > 0 && box.Width > 0)
        {
            // A thumbnail needs only so many pixels across the page.
            dpi = Math.Min(dpi, Math.Max(10, width * 72.0 / box.Width));
        }
        double scale = dpi / 72;
        Pix canvas = Pix.Create(Math.Max(1, (int)Math.Round(box.Width * scale)),
                                Math.Max(1, (int)Math.Round(box.Height * scale)), 32);
        canvas.SetAll();
        SetDpi(canvas, dpi);

        ImportException? failure = null;
        bool painted = false;
        foreach (IPdfImage image in images)
        {
            // PDF space has its origin at the bottom left; images are taken as upright rectangles.
            PdfRectangle r = image.BoundingBox;
            int x = (int)Math.Round((r.Left - box.Left) * scale);
            int y = (int)Math.Round((box.Top - r.Top) * scale);
            int w = (int)Math.Round(r.Width * scale);
            int h = (int)Math.Round(r.Height * scale);
            if (w < 1 || h < 1)
            {
                continue;
            }
            try
            {
                int reduction = width > 0 ? Reduction(image.WidthInSamples, w) : 1;
                Pix pix = Fit(PdfImageDecoder.Decode(image, pageNumber, reduction), w, h).ConvertTo32();
                if (image.MaskImage == null)
                {
                    canvas.Rasterop(x, y, w, h, L.PIX_SRC, pix, 0, 0);
                }
                else
                {
                    canvas = canvas.BlendWithGrayMask(pix, MaskOf(image, pageNumber, w, h), x, y);
                }
                painted = true;
            }
            catch (ImportException e)
            {
                // One unreadable layer (a logo, say) should not lose the page; the rest is still shown.
                failure ??= e;
            }
        }
        if (!painted)
        {
            throw failure ?? new ImportException($"Page {pageNumber} of the PDF has no image this sample can read.");
        }
        return canvas;
    }

    // The mask of an image as 8 bit opacity: 255 where the image is painted, 0 where the page shows through. A soft mask
    // (SMask) stores the opacity itself; a stencil mask (Mask) paints where its sample is 0, unless its Decode flips it.
    private static Pix MaskOf(IPdfImage image, int pageNumber, int w, int h)
    {
        IPdfImage mask = image.MaskImage!;
        Pix grey = Fit(PdfImageDecoder.Decode(mask, pageNumber), w, h).ConvertTo8(false);
        // The decoder applies the Decode array of a one bit mask itself (FromSamples).
        bool flipped = mask.BitsPerComponent != 1 && mask.Decode.Count >= 2 && mask.Decode[0] > mask.Decode[1];
        bool stencil = mask.IsImageMask || !image.ImageDictionary.ContainsKey(NameToken.Smask);
        return stencil != flipped ? Pix.Invert(null, grey) : grey;
    }

    private static Pix Fit(Pix pix, int w, int h) => pix.Width == w && pix.Height == h ? pix : pix.ScaleToSize(w, h);

    private static void SetDpi(Pix pix, double dpi)
    {
        int rounded = (int)Math.Round(dpi);
        if (rounded is >= 70 and <= 1200)
        {
            pix.XRes = rounded;
            pix.YRes = rounded;
        }
    }
}

/// <summary>
/// The filters of PdfPig with a working JBIG2 decoder: PdfPig itself cannot decode JBIG2, the black and white compression
/// that many scanned books use for their text pages.
/// </summary>
internal sealed class Jbig2FilterProvider : IFilterProvider
{
    public static readonly Jbig2FilterProvider Instance = new();

    private readonly IFilter jbig2_ = new PdfboxJbig2DecodeFilter();

    public IReadOnlyList<IFilter> GetFilters(DictionaryToken dictionary) =>
        Swap(DefaultFilterProvider.Instance.GetFilters(dictionary));

    public IReadOnlyList<IFilter> GetNamedFilters(IReadOnlyList<NameToken> names) =>
        Swap(DefaultFilterProvider.Instance.GetNamedFilters(names));

    public IReadOnlyList<IFilter> GetAllFilters() => Swap(DefaultFilterProvider.Instance.GetAllFilters());

    private IReadOnlyList<IFilter> Swap(IReadOnlyList<IFilter> filters) =>
        filters.Select(f => f is Jbig2DecodeFilter ? jbig2_ : f).ToList();
}

/// <summary>Turns the image of a PDF page into a Leptonica image: JPEG as it is, other kinds by their decoded samples.</summary>
public static class PdfImageDecoder
{
    /// <summary>
    /// Decodes the image. <paramref name="reduction"/> (2, 4 or 8) decodes a JPEG image at that fraction of its size, which
    /// is much faster (thumbnails); other kinds are decoded whole.
    /// </summary>
    public static Pix Decode(IPdfImage image, int pageNumber, int reduction = 1)
    {
        // JPEG (and JPEG 2000) images are stored whole; PdfPig leaves them encoded.
        if (image.TryGetBytesAsMemory(out Memory<byte> decoded) && IsEncodedImage(decoded.Span))
        {
            return ReadEncoded(decoded.Span, reduction);
        }
        if (IsEncodedImage(image.RawMemory.Span))
        {
            return ReadEncoded(image.RawMemory.Span, reduction);
        }
        // A black and white image (JBIG2, CCITT, Flate) is made from its samples directly. Through PNG a scanned page would
        // pass a colour copy thirty times its size, and in the browser such big temporary buffers make the memory grow.
        bool blackAndWhite = image.BitsPerComponent == 1 &&
                             (image.IsImageMask || image.ColorSpaceDetails?.Type == ColorSpace.DeviceGray);
        if (blackAndWhite && decoded.Length >= (image.WidthInSamples + 7) / 8 * image.HeightInSamples)
        {
            return FromSamples(image, decoded.Span);
        }
        // Colour and the rest: PdfPig converts them to PNG.
        if (image.TryGetPng(out byte[]? png) && png != null)
        {
            return Pix.ReadMem(png);
        }
        // Raw samples of an eight bit grey image.
        if (decoded.Length > 0 && image.BitsPerComponent == 8)
        {
            return FromSamples(image, decoded.Span);
        }
        throw new ImportException($"Page {pageNumber} of the PDF has an image in a format this sample cannot read.");
    }

    // JPEG and JPEG 2000 can both be decoded at a fraction of their size.
    private static Pix ReadEncoded(ReadOnlySpan<byte> data, int reduction)
    {
        if (reduction > 1 && data.Length > 12)
        {
            if (data[0] == 0xFF && data[1] == 0xD8)
            {
                return Pix.ReadMemJpeg(data, 0, reduction);
            }
            bool jp2 = data[4] == (byte)'j' && data[5] == (byte)'P' && data[6] == (byte)' ' && data[7] == (byte)' ';
            bool codestream = data[0] == 0xFF && data[1] == 0x4F && data[2] == 0xFF && data[3] == 0x51;
            if (jp2 || codestream)
            {
                try
                {
                    return Pix.ReadMemJp2k(data, reduction);
                }
                catch (LeptonicaException)
                {
                    // Fewer resolution levels than the reduction asks for: whole.
                }
            }
        }
        return Pix.ReadMem(data);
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
