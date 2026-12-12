// The EPUB 3 exporter: mimetype (first, stored), META-INF/container.xml, OEBPS/content.opf, nav.xhtml, styles.css, one XHTML
// file per section and the pictures in OEBPS/images. Reflowable: font sizes are not written, the reader chooses them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Writes a <see cref="Book"/> as EPUB 3.</summary>
public static class EpubExporter
{
    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string EpubNamespace = "http://www.idpf.org/2007/ops";

    private const string Css =
        "body { font-family: serif; line-height: 1.3; margin: 0 4%; }\n" +
        "h1, h2, h3 { font-family: sans-serif; text-align: left; page-break-after: avoid; }\n" +
        "h1 { font-size: 1.6em; margin: 1.2em 0 0.6em 0; }\n" +
        "h2 { font-size: 1.3em; margin: 1.1em 0 0.5em 0; }\n" +
        "h3 { font-size: 1.1em; margin: 1em 0 0.4em 0; }\n" +
        "p { margin: 0; text-align: left; }\n" +
        "p.indent { text-indent: 1.5em; }\n" +
        "p.center, h1.center, h2.center, h3.center { text-align: center; text-indent: 0; }\n" +
        "p.right, h1.right, h2.right, h3.right { text-align: right; text-indent: 0; }\n" +
        "p.justify { text-align: justify; }\n" +
        "figure { margin: 1em 0; text-align: center; }\n" +
        "figure img { max-width: 100%; height: auto; }\n" +
        "figcaption { font-size: 0.9em; font-style: italic; }\n" +
        // A picture that the text flows around; its width is a share of the text column, as on the page.
        "figure.left { float: left; margin: 0.2em 1em 0.5em 0; }\n" +
        "figure.right { float: right; margin: 0.2em 0 0.5em 1em; }\n" +
        "figure.left img, figure.right img { width: 100%; }\n" +
        "h1, h2, h3, table { clear: both; }\n" +
        "table { border-collapse: collapse; margin: 1em auto; }\n" +
        "td { border: 1px solid #888; padding: 0.2em 0.5em; vertical-align: top; }\n";

    /// <summary>Writes the book to a stream, which must be able to seek.</summary>
    /// <param name="book">The book.</param>
    /// <param name="output">The stream.</param>
    public static void Write(Book book, Stream output)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(output);
        string language = book.Languages.Count > 0 ? LanguageCodes.ToIso1(book.Languages[0]) : "und";
        string identifier = "urn:uuid:" + Guid.NewGuid().ToString("D", CultureInfo.InvariantCulture);

        var images = new List<Picture>();
        var sectionFiles = new List<(string File, string Title)>();
        var sectionXml = new List<string>();
        for (int i = 0; i < book.Sections.Count; i++)
        {
            Section section = book.Sections[i];
            string title = string.IsNullOrWhiteSpace(section.Title)
                ? (i == 0 ? book.Title : "Part " + (i + 1).ToString(CultureInfo.InvariantCulture))
                : section.Title!.Trim();
            sectionFiles.Add(("sec" + (i + 1).ToString("D4", CultureInfo.InvariantCulture) + ".xhtml", title));
            sectionXml.Add(SectionDocument(section, title, language, images));
        }
        if (sectionFiles.Count == 0)
        {
            // An EPUB needs at least one content document.
            sectionFiles.Add(("sec0001.xhtml", book.Title));
            sectionXml.Add(SectionDocument(new Section(null, Array.Empty<Block>()), book.Title, language, images));
        }

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        // The mimetype file comes first and is stored without compression, as the container format demands.
        AddText(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
        AddText(zip, "META-INF/container.xml",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">\n" +
                "  <rootfiles>\n" +
                "    <rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/>\n" +
                "  </rootfiles>\n" +
                "</container>\n",
                CompressionLevel.Optimal);
        AddText(zip, "OEBPS/styles.css", Css, CompressionLevel.Optimal);
        for (int i = 0; i < sectionFiles.Count; i++)
        {
            AddText(zip, "OEBPS/" + sectionFiles[i].File, sectionXml[i], CompressionLevel.Optimal);
        }
        for (int i = 0; i < images.Count; i++)
        {
            ZipArchiveEntry entry = zip.CreateEntry("OEBPS/images/" + ImageName(i), CompressionLevel.NoCompression);
            using Stream stream = entry.Open();
            stream.Write(images[i].Png, 0, images[i].Png.Length);
        }
        AddText(zip, "OEBPS/nav.xhtml", NavDocument(book, sectionFiles, language), CompressionLevel.Optimal);
        AddText(zip, "OEBPS/content.opf", PackageDocument(book, sectionFiles, images.Count, language, identifier),
                CompressionLevel.Optimal);
    }

    /// <summary>Writes the book to a file.</summary>
    /// <param name="book">The book.</param>
    /// <param name="path">The path; an existing file is replaced.</param>
    public static void Save(Book book, string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Write(book, file);
    }

    private static string ImageName(int index) => "img" + (index + 1).ToString("D4", CultureInfo.InvariantCulture) + ".png";

    private static void AddText(ZipArchive zip, string name, string content, CompressionLevel level)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        using Stream stream = entry.Open();
        byte[] bytes = new UTF8Encoding(false).GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static XmlWriterSettings Settings(StringWriter writer) => new XmlWriterSettings
    {
        OmitXmlDeclaration = false,
        Indent = false,
        CloseOutput = false,
    };

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }

    private static string SectionDocument(Section section, string title, string language, List<Picture> images)
    {
        var text = new Utf8StringWriter();
        using (XmlWriter xml = XmlWriter.Create(text, Settings(text)))
        {
            xml.WriteStartDocument();
            xml.WriteDocType("html", null, null, null);
            xml.WriteStartElement("html", XhtmlNamespace);
            xml.WriteAttributeString("xmlns", "epub", null, EpubNamespace);
            xml.WriteAttributeString("xml", "lang", null, language);
            xml.WriteAttributeString("lang", language);
            xml.WriteWhitespace("\n");
            WriteHead(xml, title);
            xml.WriteWhitespace("\n");
            xml.WriteStartElement("body");
            xml.WriteWhitespace("\n");
            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                xml.WriteElementString("h1", TextUtil.XmlClean(section.Title!));
                xml.WriteWhitespace("\n");
            }
            foreach (Block block in section.Blocks)
            {
                switch (block)
                {
                    case Paragraph paragraph:
                        WriteParagraph(xml, paragraph);
                        break;
                    case Picture picture:
                        WritePicture(xml, picture, images);
                        break;
                    case Table table:
                        WriteTable(xml, table);
                        break;
                }
                xml.WriteWhitespace("\n");
            }
            xml.WriteEndElement();
            xml.WriteWhitespace("\n");
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return text.ToString();
    }

    // The head of a content document: the charset, the title and the style sheet.
    private static void WriteHead(XmlWriter xml, string title)
    {
        xml.WriteStartElement("head");
        xml.WriteStartElement("meta");
        xml.WriteAttributeString("charset", "utf-8");
        xml.WriteEndElement();
        xml.WriteElementString("title", TextUtil.XmlClean(title));
        xml.WriteStartElement("link");
        xml.WriteAttributeString("rel", "stylesheet");
        xml.WriteAttributeString("type", "text/css");
        xml.WriteAttributeString("href", "styles.css");
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    private static void WriteParagraph(XmlWriter xml, Paragraph paragraph)
    {
        if (TextUtil.PlainText(paragraph.Spans).Trim().Length == 0)
        {
            return;
        }
        int level = paragraph.Style.HeadingLevel;
        string name = level == 0 ? "p" : "h" + Math.Min(Math.Max(level, 1), 3).ToString(CultureInfo.InvariantCulture);
        if (level == 1)
        {
            // A level 1 heading that stayed in a section (a section always starts with its own title) is a second level.
            name = "h2";
        }
        xml.WriteStartElement(name);
        string? css = ClassOf(paragraph.Style);
        if (css != null)
        {
            xml.WriteAttributeString("class", css);
        }
        foreach (Span span in paragraph.Spans)
        {
            string text = TextUtil.XmlClean(span.Text);
            if (level > 0)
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
                xml.WriteStartElement("em");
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
    }

    private static string? ClassOf(ParagraphStyle style)
    {
        var classes = new List<string>();
        if (style.Alignment == Alignment.Center)
        {
            classes.Add("center");
        }
        else if (style.Alignment == Alignment.Right)
        {
            classes.Add("right");
        }
        else if (style.Alignment == Alignment.Justify && style.HeadingLevel == 0)
        {
            classes.Add("justify");
        }
        if (style.FirstLineIndent && style.HeadingLevel == 0 && style.Alignment != Alignment.Center)
        {
            classes.Add("indent");
        }
        return classes.Count == 0 ? null : string.Join(" ", classes);
    }

    private static void WritePicture(XmlWriter xml, Picture picture, List<Picture> images)
    {
        images.Add(picture);
        xml.WriteStartElement("figure");
        if (picture.Wrap != Wrap.None)
        {
            xml.WriteAttributeString("class", picture.Wrap == Wrap.Left ? "left" : "right");
            double percent = Math.Round(Math.Clamp(picture.ColumnShare, 0.1, 1) * 100, 1);
            xml.WriteAttributeString("style", "width: " + percent.ToString(CultureInfo.InvariantCulture) + "%");
        }
        xml.WriteStartElement("img");
        xml.WriteAttributeString("src", "images/" + ImageName(images.Count - 1));
        xml.WriteAttributeString("alt", TextUtil.XmlClean(picture.Caption ?? string.Empty));
        xml.WriteAttributeString("width", picture.PixelWidth.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("height", picture.PixelHeight.ToString(CultureInfo.InvariantCulture));
        xml.WriteEndElement();
        if (!string.IsNullOrWhiteSpace(picture.Caption))
        {
            xml.WriteElementString("figcaption", TextUtil.XmlClean(picture.Caption!));
        }
        xml.WriteEndElement();
    }

    private static void WriteTable(XmlWriter xml, Table table)
    {
        xml.WriteStartElement("table");
        xml.WriteStartElement("tbody");
        foreach (IReadOnlyList<string> row in table.Rows)
        {
            xml.WriteStartElement("tr");
            foreach (string cell in row)
            {
                xml.WriteStartElement("td");
                xml.WriteString(TextUtil.XmlClean(cell));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    private static string NavDocument(Book book, List<(string File, string Title)> sections, string language)
    {
        var text = new Utf8StringWriter();
        using (XmlWriter xml = XmlWriter.Create(text, Settings(text)))
        {
            xml.WriteStartDocument();
            xml.WriteDocType("html", null, null, null);
            xml.WriteStartElement("html", XhtmlNamespace);
            xml.WriteAttributeString("xmlns", "epub", null, EpubNamespace);
            xml.WriteAttributeString("xml", "lang", null, language);
            xml.WriteAttributeString("lang", language);
            xml.WriteWhitespace("\n");
            WriteHead(xml, book.Title);
            xml.WriteWhitespace("\n");
            xml.WriteStartElement("body");
            xml.WriteStartElement("nav");
            xml.WriteAttributeString("epub", "type", EpubNamespace, "toc");
            xml.WriteAttributeString("id", "toc");
            xml.WriteElementString("h1", TextUtil.XmlClean(book.Title));
            xml.WriteStartElement("ol");
            foreach ((string file, string title) in sections)
            {
                xml.WriteWhitespace("\n");
                xml.WriteStartElement("li");
                xml.WriteStartElement("a");
                xml.WriteAttributeString("href", file);
                xml.WriteString(TextUtil.XmlClean(title));
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            xml.WriteWhitespace("\n");
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return text.ToString();
    }

    private static string PackageDocument(Book book, List<(string File, string Title)> sections, int imageCount, string language,
                                          string identifier)
    {
        var text = new Utf8StringWriter();
        using (XmlWriter xml = XmlWriter.Create(text, Settings(text)))
        {
            xml.WriteStartDocument();
            xml.WriteStartElement("package", "http://www.idpf.org/2007/opf");
            xml.WriteAttributeString("version", "3.0");
            xml.WriteAttributeString("unique-identifier", "bookid");
            xml.WriteAttributeString("xml", "lang", null, language);
            xml.WriteWhitespace("\n");
            xml.WriteStartElement("metadata", "http://www.idpf.org/2007/opf");
            xml.WriteAttributeString("xmlns", "dc", null, "http://purl.org/dc/elements/1.1/");
            xml.WriteStartElement("dc", "identifier", "http://purl.org/dc/elements/1.1/");
            xml.WriteAttributeString("id", "bookid");
            xml.WriteString(identifier);
            xml.WriteEndElement();
            xml.WriteElementString("dc", "title", "http://purl.org/dc/elements/1.1/", TextUtil.XmlClean(book.Title));
            xml.WriteElementString("dc", "language", "http://purl.org/dc/elements/1.1/", language);
            xml.WriteStartElement("meta", "http://www.idpf.org/2007/opf");
            xml.WriteAttributeString("property", "dcterms:modified");
            xml.WriteString(DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteWhitespace("\n");
            xml.WriteStartElement("manifest", "http://www.idpf.org/2007/opf");
            Item(xml, "nav", "nav.xhtml", "application/xhtml+xml", "nav");
            Item(xml, "css", "styles.css", "text/css", null);
            for (int i = 0; i < sections.Count; i++)
            {
                Item(xml, "sec" + (i + 1).ToString("D4", CultureInfo.InvariantCulture), sections[i].File,
                     "application/xhtml+xml", null);
            }
            for (int i = 0; i < imageCount; i++)
            {
                Item(xml, "img" + (i + 1).ToString("D4", CultureInfo.InvariantCulture), "images/" + ImageName(i), "image/png", null);
            }
            xml.WriteEndElement();
            xml.WriteWhitespace("\n");
            xml.WriteStartElement("spine", "http://www.idpf.org/2007/opf");
            for (int i = 0; i < sections.Count; i++)
            {
                xml.WriteStartElement("itemref", "http://www.idpf.org/2007/opf");
                xml.WriteAttributeString("idref", "sec" + (i + 1).ToString("D4", CultureInfo.InvariantCulture));
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return text.ToString();
    }

    private static void Item(XmlWriter xml, string id, string href, string mediaType, string? properties)
    {
        xml.WriteStartElement("item", "http://www.idpf.org/2007/opf");
        xml.WriteAttributeString("id", id);
        xml.WriteAttributeString("href", href);
        xml.WriteAttributeString("media-type", mediaType);
        if (properties != null)
        {
            xml.WriteAttributeString("properties", properties);
        }
        xml.WriteEndElement();
    }
}
