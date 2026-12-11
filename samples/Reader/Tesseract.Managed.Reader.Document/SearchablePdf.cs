// Joins the one-page searchable PDFs that the engine makes into one document.
using System;
using System.Collections.Generic;
using System.IO;
using UglyToad.PdfPig.Writer;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Builds the searchable PDF of a book from the per-page PDFs of the recognition.</summary>
public static class SearchablePdf
{
    /// <summary>Merges the PDFs into one, the pages in the order of the list.</summary>
    /// <param name="pages">One PDF per page (OcrPage.Pdf), in page order.</param>
    /// <returns>The bytes of the merged PDF.</returns>
    public static byte[] Merge(IReadOnlyList<byte[]> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            throw new ArgumentException("There are no pages to merge.", nameof(pages));
        }
        return PdfMerger.Merge(pages);
    }

    /// <summary>Merges the PDFs and writes the result to a file; an existing file is replaced.</summary>
    public static void Save(IReadOnlyList<byte[]> pages, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        File.WriteAllBytes(path, Merge(pages));
    }
}
