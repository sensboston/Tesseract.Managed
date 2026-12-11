// The FictionBook 2.1 exporter: one XML file with the description, the body of sections and the pictures as base64 binaries.
// Level 1 headings are the titles of the sections, lower levels are subtitles; FB2 has no alignment and no font sizes.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Writes a <see cref="Book"/> as FictionBook 2.1 (.fb2).</summary>
public static class Fb2Exporter
{
    internal const string FictionBookNamespace = "http://www.gribuser.ru/xml/fictionbook/2.0";
    internal const string XLinkNamespace = "http://www.w3.org/1999/xlink";

    /// <summary>Writes the book to a stream as UTF-8 XML.</summary>
    /// <param name="book">The book.</param>
    /// <param name="output">The stream.</param>
    public static void Write(Book book, Stream output)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(output);
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            // No indentation: it would put white space into the text between styled spans. Line breaks are written by hand
            // between the blocks.
            Indent = false,
            CloseOutput = false,
        };
        using XmlWriter xml = XmlWriter.Create(output, settings);
        var images = new List<Picture>();
        xml.WriteStartDocument();
        xml.WriteStartElement("FictionBook", FictionBookNamespace);
        xml.WriteAttributeString("xmlns", "l", null, XLinkNamespace);
        xml.WriteWhitespace("\n");
        WriteDescription(xml, book);
        xml.WriteWhitespace("\n");
        xml.WriteStartElement("body");
        xml.WriteWhitespace("\n");
        xml.WriteStartElement("title");
        WriteTextElement(xml, "p", book.Title);
        xml.WriteEndElement();
        xml.WriteWhitespace("\n");
        foreach (Section section in book.Sections)
        {
            WriteSection(xml, section, images);
            xml.WriteWhitespace("\n");
        }
        xml.WriteEndElement();
        xml.WriteWhitespace("\n");
        for (int i = 0; i < images.Count; i++)
        {
            xml.WriteStartElement("binary");
            xml.WriteAttributeString("id", ImageId(i));
            xml.WriteAttributeString("content-type", "image/png");
            xml.WriteBase64(images[i].Png, 0, images[i].Png.Length);
            xml.WriteEndElement();
            xml.WriteWhitespace("\n");
        }
        xml.WriteEndElement();
        xml.WriteEndDocument();
    }

    /// <summary>Writes the book to a file.</summary>
    /// <param name="book">The book.</param>
    /// <param name="path">The path; an existing file is replaced.</param>
    public static void Save(Book book, string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(book, file);
    }

    private static string ImageId(int index) => "img" + (index + 1).ToString("D4", CultureInfo.InvariantCulture) + ".png";

    private static void WriteDescription(XmlWriter xml, Book book)
    {
        string language = book.Languages.Count > 0 ? LanguageCodes.ToIso1(book.Languages[0]) : "und";
        xml.WriteStartElement("description");
        xml.WriteStartElement("title-info");
        xml.WriteElementString("genre", "prose");
        xml.WriteStartElement("author");
        xml.WriteElementString("first-name", "Unknown");
        xml.WriteElementString("last-name", "Unknown");
        xml.WriteEndElement();
        WriteTextElement(xml, "book-title", book.Title);
        xml.WriteElementString("lang", language);
        xml.WriteEndElement();
        xml.WriteStartElement("document-info");
        xml.WriteStartElement("author");
        xml.WriteElementString("nickname", "Tesseract.Managed Reader");
        xml.WriteEndElement();
        xml.WriteElementString("program-used", "Tesseract.Managed Reader");
        DateTime now = DateTime.UtcNow;
        xml.WriteStartElement("date");
        xml.WriteAttributeString("value", now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        xml.WriteString(now.ToString("d MMMM yyyy", CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        xml.WriteElementString("id", Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture));
        xml.WriteElementString("version", "1.0");
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    private static void WriteTextElement(XmlWriter xml, string name, string text)
    {
        xml.WriteStartElement(name);
        xml.WriteString(TextUtil.XmlClean(text));
        xml.WriteEndElement();
    }

    private static void WriteSection(XmlWriter xml, Section section, List<Picture> images)
    {
        xml.WriteStartElement("section");
        if (!string.IsNullOrWhiteSpace(section.Title))
        {
            xml.WriteStartElement("title");
            WriteTextElement(xml, "p", section.Title!);
            xml.WriteEndElement();
            xml.WriteWhitespace("\n");
        }
        int written = 0;
        foreach (Block block in section.Blocks)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    if (WriteParagraph(xml, paragraph))
                    {
                        written++;
                    }
                    break;
                case Picture picture:
                    WritePicture(xml, picture, images);
                    written++;
                    break;
                case Table table:
                    WriteTable(xml, table);
                    written++;
                    break;
            }
            xml.WriteWhitespace("\n");
        }
        if (written == 0)
        {
            // A section must have content.
            xml.WriteElementString("empty-line", string.Empty);
        }
        xml.WriteEndElement();
    }

    private static bool WriteParagraph(XmlWriter xml, Paragraph paragraph)
    {
        if (TextUtil.PlainText(paragraph.Spans).Trim().Length == 0)
        {
            return false;
        }
        // The level 2 and 3 headings are subtitles; the text is plain there (the style is the heading).
        bool heading = paragraph.Style.HeadingLevel > 0;
        xml.WriteStartElement(heading ? "subtitle" : "p");
        foreach (Span span in paragraph.Spans)
        {
            string text = TextUtil.XmlClean(span.Text);
            if (heading)
            {
                xml.WriteString(text);
                continue;
            }
            if (span.Bold)
            {
                xml.WriteStartElement("strong");
            }
            if (span.Italic)
            {
                xml.WriteStartElement("emphasis");
            }
            xml.WriteString(text);
            if (span.Italic)
            {
                xml.WriteEndElement();
            }
            if (span.Bold)
            {
                xml.WriteEndElement();
            }
        }
        xml.WriteEndElement();
        return true;
    }

    private static void WritePicture(XmlWriter xml, Picture picture, List<Picture> images)
    {
        images.Add(picture);
        xml.WriteStartElement("image");
        xml.WriteAttributeString("l", "href", XLinkNamespace, "#" + ImageId(images.Count - 1));
        xml.WriteEndElement();
        if (!string.IsNullOrWhiteSpace(picture.Caption))
        {
            xml.WriteStartElement("p");
            xml.WriteStartElement("emphasis");
            xml.WriteString(TextUtil.XmlClean(picture.Caption!));
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
    }

    private static void WriteTable(XmlWriter xml, Table table)
    {
        xml.WriteStartElement("table");
        foreach (IReadOnlyList<string> row in table.Rows)
        {
            xml.WriteStartElement("tr");
            foreach (string cell in row)
            {
                WriteTextElement(xml, "td", cell);
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
    }
}
