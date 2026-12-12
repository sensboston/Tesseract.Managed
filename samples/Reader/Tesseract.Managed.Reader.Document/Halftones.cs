// The photographs and engravings of a page (halftones), found by the page segmentation of Leptonica. The layout analysis of
// the engine often cuts a photograph into pieces, lets a column of text run over it, takes its dark patches for text, or
// misses it. Leptonica finds the halftone regions of a page well: each one becomes one picture, the pieces of pictures of
// the engine in it are dropped, and the "text" that the engine read in it (letters made of the dots of the photograph) is
// removed. The lines of the text beside the picture stay.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class Halftones
{
    // The smallest side of a halftone region that is a picture, in pixels of the page.
    private const int MinSide = 60;

    internal static OcrPage Find(OcrPage page, Func<Pix?> getImage)
    {
        // Only on pages where the engine saw something else than text: a page of plain text needs no page image.
        if (!page.Blocks.Any(b => !IsText(b.Type)) || page.Width <= 0 || page.Height <= 0 || getImage() is not Pix image)
        {
            return page;
        }
        List<OcrRect> regions = Regions(image, (double)page.Width / image.Width, (double)page.Height / image.Height);
        if (regions.Count == 0)
        {
            return page;
        }
        var blocks = new List<OcrBlock>();
        foreach (OcrBlock block in page.Blocks)
        {
            if (!IsText(block.Type))
            {
                // A piece of a picture of the engine in a halftone region is replaced by the region.
                if (!regions.Any(r => MostlyInside(block.Bounds, r)))
                {
                    blocks.Add(block);
                }
                continue;
            }
            // The lines of the text that lie in a picture are removed.
            var paragraphs = new List<OcrParagraph>();
            foreach (OcrParagraph paragraph in block.Paragraphs)
            {
                var lines = paragraph.Lines.Where(l => !regions.Any(r => MostlyInside(l.Bounds, r))).ToList();
                if (lines.Count > 0)
                {
                    paragraphs.Add(lines.Count == paragraph.Lines.Count
                                       ? paragraph
                                       : paragraph with { Bounds = Union(lines.Select(l => l.Bounds)), Lines = lines });
                }
            }
            if (paragraphs.Count > 0)
            {
                blocks.Add(block with { Bounds = Union(paragraphs.Select(p => p.Bounds)), Paragraphs = paragraphs });
            }
        }
        foreach (OcrRect r in regions)
        {
            blocks.Add(new OcrBlock(PolyBlockType.PT_FLOWING_IMAGE, r, null, default, default, default, 0, Array.Empty<OcrParagraph>()));
        }
        return page with { Blocks = blocks };
    }

    // The halftone regions of the page image, in the pixels of the page that the engine saw.
    private static List<OcrRect> Regions(Pix image, double sx, double sy)
    {
        var result = new List<OcrRect>();
        Pix binary = image.Depth == 1 ? image : image.ConvertTo1(128);
        // The segmentation of Leptonica works at 150 to 200 ppi: a page of a scan is halved.
        int factor = binary.Width >= 1200 ? 2 : 1;
        Pix small = factor == 2 ? binary.ReduceRankBinaryCascade(1, 0, 0, 0) : binary;
        Pix mask = small.GenerateHalftoneMask(out bool found, null);
        if (!found)
        {
            return result;
        }
        Boxa boxes = mask.ConnCompBB(8);
        for (int i = 0; i < boxes.Count; i++)
        {
            Box b = boxes.GetBox(i, L.L_CLONE);
            var r = new OcrRect((int)(b.X * factor * sx), (int)(b.Y * factor * sy), (int)(b.Width * factor * sx),
                                (int)(b.Height * factor * sy));
            if (r.Width >= MinSide && r.Height >= MinSide)
            {
                result.Add(r);
            }
        }
        return result;
    }

    // Half or more of the area of the first rectangle is inside the second.
    private static bool MostlyInside(OcrRect a, OcrRect b)
    {
        long w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        long h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w > 0 && h > 0 && 2 * w * h >= (long)a.Width * a.Height;
    }

    private static OcrRect Union(IEnumerable<OcrRect> rects)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (OcrRect r in rects)
        {
            left = Math.Min(left, r.Left);
            top = Math.Min(top, r.Top);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }
        return new OcrRect(left, top, right - left, bottom - top);
    }

    private static bool IsText(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT || type == PolyBlockType.PT_PULLOUT_TEXT ||
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_VERTICAL_TEXT || type == PolyBlockType.PT_TABLE ||
        type == PolyBlockType.PT_UNKNOWN;
}
