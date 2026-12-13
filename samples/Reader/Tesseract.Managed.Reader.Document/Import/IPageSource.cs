using System;
using Leptonica;

namespace Tesseract.Managed.Reader.Import;

/// <summary>The pages of one book as images. Every source (folder, PDF, DjVu) is read through this interface.</summary>
public interface IPageSource : IDisposable
{
    /// <summary>A name for the book: the file or folder name without the extension.</summary>
    string Name { get; }

    /// <summary>What was opened, for the title bar, for example "PDF, 120 pages".</summary>
    string Description { get; }

    /// <summary>The number of pages.</summary>
    int PageCount { get; }

    /// <summary>
    /// Reads one page (counted from 0) as a new image. It can be called from any thread, one call at a time or many:
    /// each source takes care of its own locking. Throws <see cref="ImportException"/> if the page has no image.
    /// </summary>
    Pix GetPage(int index);

    /// <summary>
    /// Reads one page for a thumbnail: an image at least <paramref name="width"/> pixels wide, or the whole page when the
    /// source cannot make a small one cheaply. A source of big JPEG scans decodes them at a fraction of their size.
    /// </summary>
    Pix GetThumbnail(int index, int width) => GetPage(index);
}

/// <summary>A problem the user can understand: a file that cannot be read, a missing tool and so on.</summary>
public sealed class ImportException : Exception
{
    public ImportException(string message) : base(message)
    {
    }

    public ImportException(string message, Exception inner) : base(message, inner)
    {
    }
}
