// The public entry of the exporters: one static class per format and a helper that picks the format by file extension.
using System;
using System.IO;

namespace Tesseract.Managed.Reader.Document;

/// <summary>The export formats.</summary>
public enum ExportFormat { Fb2, Epub, Docx }

/// <summary>Writes a <see cref="Book"/> in one of the formats.</summary>
public static class BookExporter
{
    /// <summary>The usual file extension of a format, with the dot.</summary>
    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Fb2 => ".fb2",
        ExportFormat.Epub => ".epub",
        ExportFormat.Docx => ".docx",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Writes the book to a stream.</summary>
    /// <param name="book">The book.</param>
    /// <param name="format">The format.</param>
    /// <param name="output">The stream; EPUB and DOCX need a stream that can seek.</param>
    public static void Write(Book book, ExportFormat format, Stream output)
    {
        switch (format)
        {
            case ExportFormat.Fb2:
                Fb2Exporter.Write(book, output);
                break;
            case ExportFormat.Epub:
                EpubExporter.Write(book, output);
                break;
            case ExportFormat.Docx:
                DocxExporter.Write(book, output);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    /// <summary>Writes the book to a file; an existing file is replaced.</summary>
    /// <param name="book">The book.</param>
    /// <param name="format">The format.</param>
    /// <param name="path">The path.</param>
    public static void Save(Book book, ExportFormat format, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Write(book, format, file);
    }
}
