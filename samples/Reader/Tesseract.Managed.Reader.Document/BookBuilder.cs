// The builder: OcrPage results -> Book. The page analysis (blocks in reading order, headings, pictures, tables) is in
// PageAnalyzer; the document level steps (header and footer removal, joining across pages, dehyphenation, sections) are in
// Reflow. This file is the public entry.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;

namespace Tesseract.Managed.Reader.Document;

/// <summary>One recognized page and its image.</summary>
/// <param name="Ocr">The result of the engine.</param>
/// <param name="LoadImage">
/// Gives the page image that was recognized (the coordinates of <see cref="Ocr"/> are pixels of this image). It is called only
/// when the page has a picture or a table that needs a picture, so a big book need not keep all images in memory. It may
/// return null: pictures are then left out.
/// </param>
public sealed record BuilderPage(OcrPage Ocr, Func<Pix?> LoadImage);

/// <summary>The options of the builder.</summary>
public sealed record BuilderOptions
{
    /// <summary>The title of the book; null to find it in the pages (<see cref="TitleFinder"/>) or take the first heading.</summary>
    public string? Title { get; init; }

    /// <summary>The title of the book if none is found, for example the file name.</summary>
    public string? FallbackTitle { get; init; }

    /// <summary>The language codes of the book (the languages the user chose or the detector found), for the metadata.</summary>
    public IReadOnlyList<string> Languages { get; init; } = Array.Empty<string>();

    /// <summary>Remove running headers, footers and page numbers from the flow. They stay in the page-level view.</summary>
    public bool RemoveHeadersAndFooters { get; init; } = true;

    /// <summary>Join a paragraph that is cut by a page break with the first paragraph of the next page.</summary>
    public bool JoinAcrossPages { get; init; } = true;

    /// <summary>Join the words that are hyphenated at the end of a line.</summary>
    public bool Dehyphenate { get; init; } = true;

    /// <summary>The smallest size (in pixels, both sides) that an image block must have to become a picture.</summary>
    public int MinPictureSide { get; init; } = 24;
}

/// <summary>Builds the document model from the pages that the engine recognized.</summary>
public static class BookBuilder
{
    /// <summary>
    /// Analyzes one page: the blocks in reading order with paragraphs, headings, pictures and tables. No document level
    /// step is applied (no header removal, no joining), so it can run right after the page is recognized.
    /// </summary>
    /// <param name="index">The index of the page in the book, from 0.</param>
    /// <param name="page">The page.</param>
    /// <param name="options">The options; null for the defaults.</param>
    /// <returns>The page-level view.</returns>
    public static Page BuildPage(int index, BuilderPage page, BuilderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        return PageAnalyzer.Analyze(index, page, options ?? new BuilderOptions());
    }

    /// <summary>Builds the book from all pages: the page-level view and the reflowed sections.</summary>
    /// <param name="pages">The pages in the order of the book.</param>
    /// <param name="options">The options; null for the defaults.</param>
    /// <param name="progress">Gets the number of pages analyzed and the number of pages after each page, from any thread; may be
    /// null.</param>
    /// <returns>The book.</returns>
    public static Book Build(IReadOnlyList<BuilderPage> pages, BuilderOptions? options = null, Action<int, int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        BuilderOptions opts = options ?? new BuilderOptions();
        if (opts.Title == null)
        {
            opts = opts with { Title = TitleFinder.Find(pages.Select(p => p.Ocr).ToList()) };
        }
        double reference = PageAnalyzer.ReferenceInches(pages.Select(p => p.Ocr));
        // The pages are analyzed on their own, so on all processors (the page images are read by the sources, which lock
        // what they need). In the browser this is one page after the other.
        // At most one page per processor: a page of a colour scan takes tens of megabytes while it is analyzed, and a pool
        // with many threads would otherwise run as many pages at once.
        var views = new Page[pages.Count];
        int done = 0;
        var parallel = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount };
        System.Threading.Tasks.Parallel.For(0, pages.Count, parallel, i =>
        {
            views[i] = PageAnalyzer.Analyze(i, pages[i], opts, reference);
            progress?.Invoke(System.Threading.Interlocked.Increment(ref done), pages.Count);
        });
        return Reflow.Build(views, opts);
    }

    /// <summary>Builds the book from page-level views that were made earlier with <see cref="BuildPage"/>.</summary>
    /// <param name="pages">The views in the order of the book.</param>
    /// <param name="options">The options; null for the defaults.</param>
    /// <returns>The book.</returns>
    public static Book Build(IReadOnlyList<Page> pages, BuilderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pages);
        return Reflow.Build(pages, options ?? new BuilderOptions());
    }
}
