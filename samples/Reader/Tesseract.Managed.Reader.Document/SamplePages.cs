using System.Collections;
using System.Collections.Generic;
using Leptonica;
using Tesseract.Managed.Reader.Import;

namespace Tesseract.Managed.Reader.Document;

/// <summary>
/// The pages of a book that the language detection looks at, read only when it gets to them (it usually needs two). A book
/// of 20 pages or more is sampled after its first tenth: the cover, the library stamps and the title pages have too little
/// text, and it is often in another language than the book.
/// </summary>
public sealed class SamplePages : IReadOnlyList<Pix>
{
    /// <summary>The most pages the detection may read before it has the samples it needs.</summary>
    public const int MaxPages = 8;

    private const int FrontMatterBookPages = 20;

    private readonly IPageSource source_;
    private readonly int first_;

    public SamplePages(IPageSource source)
    {
        source_ = source;
        int count = source.PageCount;
        first_ = count >= FrontMatterBookPages ? count / 10 : 0;
        Count = System.Math.Min(MaxPages, count - first_);
    }

    public int Count { get; }

    public Pix this[int index] => source_.GetPage(first_ + index);

    public IEnumerator<Pix> GetEnumerator()
    {
        for (int i = 0; i < Count; i++)
        {
            Pix? page = null;
            try
            {
                page = source_.GetPage(first_ + i);
            }
            catch (ImportException)
            {
                // A page without an image is not a sample.
            }
            if (page != null)
            {
                yield return page;
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
