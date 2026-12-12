// The recognized pages as the app keeps them: without the symbols, which nothing in the Reader uses.
using System;
using System.Linq;

namespace Tesseract.Managed.Reader.Document;

/// <summary>
/// A recognized page holds every symbol of every word: a page of a book takes about 350 KB with them and 60 KB without. The
/// Reader shows and exports words, lines and blocks only, so a long book is kept without the symbols (in the browser the
/// memory is scarce).
/// </summary>
public static class PageResults
{
    public static OcrPage WithoutSymbols(OcrPage page) => page with
    {
        Blocks = page.Blocks.Select(b => b with
        {
            Paragraphs = b.Paragraphs.Select(p => p with
            {
                Lines = p.Lines.Select(l => l with
                {
                    Words = l.Words.Select(w => w with { Symbols = Array.Empty<OcrSymbol>() }).ToArray(),
                }).ToArray(),
            }).ToArray(),
        }).ToArray(),
    };
}
