using System.Collections.Generic;

namespace Tesseract.Managed.Reader.Document;

/// <summary>
/// A book on the recognition server of the site, as the page in the browser sees it. The server keeps the file and the
/// recognized pages under the SHA-256 of the file, so opening the same file again finds them, and it goes on recognizing
/// when the page is closed.
/// </summary>
public sealed class ServerBook
{
    /// <summary>The file name the book was sent with.</summary>
    public string Name { get; set; } = "";

    /// <summary>The number of pages.</summary>
    public int Pages { get; set; }

    /// <summary>The languages of the recognized pages, such as "rus+eng"; empty before the first recognition.</summary>
    public string Languages { get; set; } = "";

    /// <summary>True when the pages are recognized with the best models.</summary>
    public bool Best { get; set; }

    /// <summary>True while the server recognizes pages of the book.</summary>
    public bool Running { get; set; }

    /// <summary>The pages (counted from 0) that are recognized.</summary>
    public List<int> Done { get; set; } = new();

    /// <summary>The pages that failed, with the reason.</summary>
    public Dictionary<int, string> Errors { get; set; } = new();
}

/// <summary>What to recognize in a book on the server.</summary>
public sealed class ServerRecognition
{
    /// <summary>
    /// The languages, such as "rus+eng". Other languages than those of the recognized pages start the book anew. Empty: the
    /// server detects them among the <see cref="Candidates"/>.
    /// </summary>
    public string Languages { get; set; } = "";

    /// <summary>The languages to detect from, when <see cref="Languages"/> is empty.</summary>
    public List<string>? Candidates { get; set; }

    /// <summary>True for the best models; changing the kind also starts the book anew.</summary>
    public bool Best { get; set; }

    /// <summary>True to make the searchable PDF of the pages too.</summary>
    public bool Pdf { get; set; }

    /// <summary>
    /// The pages to recognize (again, when they are done) and no others; null for all the pages that are not done yet, the
    /// failed ones included.
    /// </summary>
    public List<int>? Pages { get; set; }
}

/// <summary>An export of a book that the server makes.</summary>
public sealed class ServerExport
{
    /// <summary>The format.</summary>
    public ExportFormat Format { get; set; }

    /// <summary>The title of the book.</summary>
    public string Title { get; set; } = "";

    /// <summary>True to use the title found in the pages instead of <see cref="Title"/> when there is one.</summary>
    public bool PreferFoundTitle { get; set; }
}

/// <summary>How far the export of a book on the server is.</summary>
public sealed class ServerExportState
{
    /// <summary>The pages built so far.</summary>
    public int Done { get; set; }

    /// <summary>The pages of the book.</summary>
    public int Total { get; set; }

    /// <summary>True when the file is ready (GET /api/books/ID/export/file).</summary>
    public bool Ready { get; set; }

    /// <summary>Why the export failed, or null.</summary>
    public string? Error { get; set; }

    /// <summary>The title of the book that was exported.</summary>
    public string Title { get; set; } = "";
}

/// <summary>How much of the file of a book has come to the server.</summary>
public sealed class ServerUpload
{
    /// <summary>The bytes so far.</summary>
    public long Length { get; set; }
}
