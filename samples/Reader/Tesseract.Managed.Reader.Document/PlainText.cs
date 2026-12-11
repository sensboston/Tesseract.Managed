// The plain text export: the text of the recognized pages in reading order.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Tesseract.Managed.Reader.Document;

/// <summary>
/// Writes the recognized pages as one UTF-8 text file (no byte order mark). Every page is its text with the line breaks of the
/// engine and one line feed at the end; the pages are separated by a form feed character (U+000C), so the page of a line can
/// be found by counting them.
/// </summary>
public static class PlainText
{
    /// <summary>The separator between two pages.</summary>
    public const char PageSeparator = '\f';

    /// <summary>Builds the text of the book.</summary>
    /// <param name="pageTexts">The text of every page (OcrPage.Text), in page order.</param>
    public static string Build(IReadOnlyList<string> pageTexts)
    {
        ArgumentNullException.ThrowIfNull(pageTexts);
        var text = new StringBuilder();
        for (int i = 0; i < pageTexts.Count; i++)
        {
            if (i > 0)
            {
                text.Append(PageSeparator);
            }
            text.Append(pageTexts[i].TrimEnd('\r', '\n')).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Writes the text to a file; an existing file is replaced.</summary>
    public static void Save(IReadOnlyList<string> pageTexts, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        File.WriteAllText(path, Build(pageTexts), new UTF8Encoding(false));
    }
}
