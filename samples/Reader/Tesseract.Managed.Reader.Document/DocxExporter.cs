// The DOCX exporter (DocumentFormat.OpenXml): the styles Normal, Heading1..3, BodyIndent (Normal with a first line indent),
// Caption and TableGrid; runs with bold, italic, size and language; inline pictures sized by the dpi of their page, floating
// pictures (the text flows around them) sized by their share of the column; tables with a grid. The page is A4 with 2 cm
// margins.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Writes a <see cref="Book"/> as a Word document (.docx).</summary>
public static class DocxExporter
{
    /// <summary>The style id of the paragraphs with a first line indent.</summary>
    public const string BodyIndentStyle = "BodyIndent";

    /// <summary>The style id of the picture captions.</summary>
    public const string CaptionStyle = "Caption";

    /// <summary>The style id of tables.</summary>
    public const string TableStyle = "TableGrid";

    // A4 with 2 cm margins, in twips; one twip is 635 EMU.
    private const int PageWidth = 11906;
    private const int PageHeight = 16838;
    private const int Margin = 1134;
    private const long EmuPerTwip = 635;
    private const long EmuPerInch = 914400;

    /// <summary>Writes the book to a stream.</summary>
    /// <param name="book">The book.</param>
    /// <param name="output">The stream; it must be able to seek and is left open.</param>
    public static void Write(Book book, Stream output)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(output);
        string language = book.Languages.Count > 0 ? LanguageCodes.ToIso1(book.Languages[0]) : "en";
        using WordprocessingDocument document = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document);
        MainDocumentPart main = document.AddMainDocumentPart();
        main.Document = new W.Document();
        var body = new W.Body();
        main.Document.AppendChild(body);
        StyleDefinitionsPart stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = Styles(language);

        var context = new Context(main, book);
        foreach (Section section in book.Sections)
        {
            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                body.AppendChild(HeadingParagraph(section.Title!.Trim(), 1));
            }
            // A picture that the text flows around is anchored in the paragraph that follows it.
            W.Run? floating = null;
            foreach (Block block in section.Blocks)
            {
                if (floating != null && block is not Paragraph)
                {
                    body.AppendChild(new W.Paragraph(floating));
                    floating = null;
                }
                switch (block)
                {
                    case Paragraph paragraph:
                        if (TextUtil.PlainText(paragraph.Spans).Trim().Length > 0)
                        {
                            W.Paragraph element = BodyParagraph(paragraph);
                            if (floating != null)
                            {
                                element.InsertAt(floating, element.ParagraphProperties == null ? 0 : 1);
                                floating = null;
                            }
                            body.AppendChild(element);
                        }
                        break;
                    // Word cannot keep a caption with a floating picture without a text box: such a picture stays in the flow.
                    case Picture { Wrap: not Wrap.None, Caption: null or "" } picture:
                        floating = FloatingRun(context, picture);
                        break;
                    case Picture picture:
                        body.AppendChild(PictureParagraph(context, picture));
                        if (!string.IsNullOrWhiteSpace(picture.Caption))
                        {
                            body.AppendChild(CaptionParagraph(picture.Caption!));
                        }
                        break;
                    case Table table:
                        body.AppendChild(TableElement(table));
                        body.AppendChild(new W.Paragraph());
                        break;
                }
            }
            if (floating != null)
            {
                body.AppendChild(new W.Paragraph(floating));
            }
        }
        // A body must end with a paragraph and then the section properties (page size and margins).
        body.AppendChild(new W.Paragraph());
        body.AppendChild(new W.SectionProperties(
            new W.PageSize { Width = PageWidth, Height = PageHeight },
            new W.PageMargin
            {
                Top = Margin, Right = (uint)Margin, Bottom = Margin, Left = (uint)Margin, Header = 708U, Footer = 708U,
                Gutter = 0U,
            }));
        main.Document.Save();
        document.PackageProperties.Title = book.Title;
        document.PackageProperties.Language = language;
        document.PackageProperties.Creator = "Tesseract.Managed Reader";
    }

    /// <summary>Writes the book to a file.</summary>
    /// <param name="book">The book.</param>
    /// <param name="path">The path; an existing file is replaced.</param>
    public static void Save(Book book, string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        Write(book, file);
    }

    private sealed class Context
    {
        internal Context(MainDocumentPart main, Book book)
        {
            Main = main;
            Book = book;
        }

        internal MainDocumentPart Main { get; }
        internal Book Book { get; }
        internal uint NextPictureId { get; set; } = 1;
    }

    private static W.Styles Styles(string language)
    {
        var styles = new W.Styles();
        styles.AppendChild(new W.DocDefaults(
            new W.RunPropertiesDefault(new W.RunPropertiesBaseStyle(
                new W.RunFonts { Ascii = "Times New Roman", HighAnsi = "Times New Roman", ComplexScript = "Times New Roman",
                                 EastAsia = "SimSun" },
                new W.FontSize { Val = "24" },
                new W.FontSizeComplexScript { Val = "24" },
                new W.Languages { Val = language, EastAsia = "zh-CN", Bidi = "ar-SA" })),
            new W.ParagraphPropertiesDefault(new W.ParagraphPropertiesBaseStyle(
                new W.SpacingBetweenLines { After = "120", Line = "276", LineRule = W.LineSpacingRuleValues.Auto }))));

        styles.AppendChild(new W.Style(new W.StyleName { Val = "Normal" }, new W.PrimaryStyle())
        {
            Type = W.StyleValues.Paragraph, StyleId = "Normal", Default = true,
        });
        styles.AppendChild(HeadingStyle(1, "36"));
        styles.AppendChild(HeadingStyle(2, "30"));
        styles.AppendChild(HeadingStyle(3, "26"));
        styles.AppendChild(new W.Style(
            new W.StyleName { Val = "Body Indent" },
            new W.BasedOn { Val = "Normal" },
            new W.PrimaryStyle(),
            new W.StyleParagraphProperties(new W.Indentation { FirstLine = "567" }))
        {
            Type = W.StyleValues.Paragraph, StyleId = BodyIndentStyle,
        });
        styles.AppendChild(new W.Style(
            new W.StyleName { Val = "caption" },
            new W.BasedOn { Val = "Normal" },
            new W.PrimaryStyle(),
            new W.StyleParagraphProperties(new W.Justification { Val = W.JustificationValues.Center }),
            new W.StyleRunProperties(new W.Italic(), new W.FontSize { Val = "20" }))
        {
            Type = W.StyleValues.Paragraph, StyleId = CaptionStyle,
        });
        styles.AppendChild(new W.Style(
            new W.StyleName { Val = "Table Grid" },
            new W.BasedOn { Val = "TableNormal" },
            new W.PrimaryStyle(),
            new W.StyleTableProperties(new W.TableBorders(
                new W.TopBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" },
                new W.LeftBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" },
                new W.BottomBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" },
                new W.RightBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" },
                new W.InsideHorizontalBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" },
                new W.InsideVerticalBorder { Val = W.BorderValues.Single, Size = 4U, Space = 0U, Color = "808080" })))
        {
            Type = W.StyleValues.Table, StyleId = TableStyle,
        });
        styles.AppendChild(new W.Style(
            new W.StyleName { Val = "Normal Table" },
            new W.PrimaryStyle(),
            new W.StyleTableProperties(new W.TableCellMarginDefault(
                new W.TopMargin { Width = "0", Type = W.TableWidthUnitValues.Dxa },
                new W.TableCellLeftMargin { Width = 108, Type = W.TableWidthValues.Dxa },
                new W.BottomMargin { Width = "0", Type = W.TableWidthUnitValues.Dxa },
                new W.TableCellRightMargin { Width = 108, Type = W.TableWidthValues.Dxa })))
        {
            Type = W.StyleValues.Table, StyleId = "TableNormal", Default = true,
        });
        return styles;
    }

    private static W.Style HeadingStyle(int level, string halfPoints)
    {
        string id = "Heading" + level.ToString(CultureInfo.InvariantCulture);
        return new W.Style(
            new W.StyleName { Val = "heading " + level.ToString(CultureInfo.InvariantCulture) },
            new W.BasedOn { Val = "Normal" },
            new W.NextParagraphStyle { Val = "Normal" },
            new W.PrimaryStyle(),
            new W.StyleParagraphProperties(
                new W.KeepNext(),
                new W.KeepLines(),
                new W.SpacingBetweenLines { Before = "240", After = "120" },
                new W.OutlineLevel { Val = level - 1 }),
            new W.StyleRunProperties(
                new W.RunFonts { Ascii = "Arial", HighAnsi = "Arial", ComplexScript = "Arial" },
                new W.Bold(),
                new W.FontSize { Val = halfPoints }))
        {
            Type = W.StyleValues.Paragraph, StyleId = id,
        };
    }

    private static W.Paragraph HeadingParagraph(string text, int level)
    {
        var paragraph = new W.Paragraph(new W.ParagraphProperties(
            new W.ParagraphStyleId { Val = "Heading" + Math.Min(Math.Max(level, 1), 3).ToString(CultureInfo.InvariantCulture) }));
        paragraph.AppendChild(new W.Run(TextElement(text)));
        return paragraph;
    }

    private static W.Text TextElement(string text) =>
        new W.Text(TextUtil.XmlClean(text)) { Space = SpaceProcessingModeValues.Preserve };

    private static W.Paragraph BodyParagraph(Paragraph source)
    {
        ParagraphStyle style = source.Style;
        var properties = new W.ParagraphProperties();
        if (style.HeadingLevel > 0)
        {
            properties.AppendChild(new W.ParagraphStyleId
            {
                Val = "Heading" + Math.Min(style.HeadingLevel, 3).ToString(CultureInfo.InvariantCulture),
            });
        }
        else if (style.FirstLineIndent)
        {
            properties.AppendChild(new W.ParagraphStyleId { Val = BodyIndentStyle });
        }
        W.JustificationValues? alignment = style.Alignment switch
        {
            Alignment.Center => W.JustificationValues.Center,
            Alignment.Right => W.JustificationValues.Right,
            Alignment.Justify => W.JustificationValues.Both,
            _ => null,
        };
        if (alignment.HasValue)
        {
            properties.AppendChild(new W.Justification { Val = alignment.Value });
        }
        var paragraph = new W.Paragraph(properties);
        foreach (Span span in source.Spans)
        {
            var run = new W.Run();
            var runProperties = new W.RunProperties();
            if (span.Bold && style.HeadingLevel == 0)
            {
                runProperties.AppendChild(new W.Bold());
            }
            if (span.Italic)
            {
                runProperties.AppendChild(new W.Italic());
            }
            if (span.SizePt.HasValue && style.HeadingLevel == 0)
            {
                string halfPoints = ((int)Math.Round(span.SizePt.Value * 2, MidpointRounding.AwayFromZero))
                                        .ToString(CultureInfo.InvariantCulture);
                runProperties.AppendChild(new W.FontSize { Val = halfPoints });
                runProperties.AppendChild(new W.FontSizeComplexScript { Val = halfPoints });
            }
            if (!string.IsNullOrEmpty(span.Language))
            {
                runProperties.AppendChild(new W.Languages { Val = LanguageCodes.ToIso1(span.Language!) });
            }
            if (runProperties.HasChildren)
            {
                run.AppendChild(runProperties);
            }
            run.AppendChild(TextElement(span.Text));
            paragraph.AppendChild(run);
        }
        return paragraph;
    }

    private static W.Paragraph CaptionParagraph(string text)
    {
        var paragraph = new W.Paragraph(new W.ParagraphProperties(new W.ParagraphStyleId { Val = CaptionStyle }));
        paragraph.AppendChild(new W.Run(TextElement(text)));
        return paragraph;
    }

    private static W.Paragraph PictureParagraph(Context context, Picture picture)
    {
        string relationship = AddImage(context, picture);

        // The size in the flow: the pixels of the crop at the resolution of its page, not wider than the text.
        int dpi = picture.PageIndex >= 0 && picture.PageIndex < context.Book.Pages.Count
                      ? Math.Max(1, context.Book.Pages[picture.PageIndex].Dpi)
                      : 300;
        long width = Math.Max(1, (long)picture.PixelWidth) * EmuPerInch / dpi;
        long height = Math.Max(1, (long)picture.PixelHeight) * EmuPerInch / dpi;
        long maxWidth = (PageWidth - 2L * Margin) * EmuPerTwip;
        long maxHeight = (PageHeight - 2L * Margin) * EmuPerTwip;
        double scale = Math.Min(1.0, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        width = Math.Max(1, (long)(width * scale));
        height = Math.Max(1, (long)(height * scale));

        uint id = context.NextPictureId++;
        var drawing = new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = width, Cy = height },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = id, Name = PictureName(id), Description = picture.Caption ?? string.Empty },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                Graphic(id, relationship, width, height))
            {
                DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U,
            });
        return new W.Paragraph(
            new W.ParagraphProperties(new W.KeepNext(), new W.Justification { Val = W.JustificationValues.Center }),
            new W.Run(drawing));
    }

    // A picture that the text flows around: anchored at the left or the right of the column, as wide as its share of the
    // column on the page, with the text on the other side (wrap square).
    private static W.Run FloatingRun(Context context, Picture picture)
    {
        string relationship = AddImage(context, picture);
        long textWidth = (PageWidth - 2L * Margin) * EmuPerTwip;
        long width = Math.Max(1, (long)(textWidth * Math.Clamp(picture.ColumnShare, 0.1, 1)));
        long height = Math.Max(1, width * Math.Max(1, picture.PixelHeight) / Math.Max(1, picture.PixelWidth));
        const uint Gap = 114300; // 0.125 inch between the picture and the text
        uint id = context.NextPictureId++;
        var anchor = new DW.Anchor(
            new DW.SimplePosition { X = 0L, Y = 0L },
            new DW.HorizontalPosition(new DW.HorizontalAlignment(picture.Wrap == Wrap.Left ? "left" : "right"))
            {
                RelativeFrom = DW.HorizontalRelativePositionValues.Column,
            },
            new DW.VerticalPosition(new DW.PositionOffset("0")) { RelativeFrom = DW.VerticalRelativePositionValues.Paragraph },
            new DW.Extent { Cx = width, Cy = height },
            new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new DW.WrapSquare { WrapText = DW.WrapTextValues.BothSides },
            new DW.DocProperties { Id = id, Name = PictureName(id), Description = string.Empty },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            Graphic(id, relationship, width, height))
        {
            DistanceFromTop = 0U, DistanceFromBottom = Gap,
            DistanceFromLeft = picture.Wrap == Wrap.Right ? Gap : 0U,
            DistanceFromRight = picture.Wrap == Wrap.Left ? Gap : 0U,
            SimplePos = false, RelativeHeight = 1U, BehindDoc = false, Locked = false, LayoutInCell = true, AllowOverlap = false,
        };
        return new W.Run(new W.Drawing(anchor));
    }

    private static string AddImage(Context context, Picture picture)
    {
        ImagePart image = context.Main.AddImagePart(ImagePartType.Png);
        using (var data = new MemoryStream(picture.Png, false))
        {
            image.FeedData(data);
        }
        return context.Main.GetIdOfPart(image);
    }

    private static string PictureName(uint id) => "Picture " + id.ToString(CultureInfo.InvariantCulture);

    private static A.Graphic Graphic(uint id, string relationship, long width, long height) =>
        new(new A.GraphicData(
            new PIC.Picture(
                new PIC.NonVisualPictureProperties(
                    new PIC.NonVisualDrawingProperties { Id = 0U, Name = PictureName(id) + ".png" },
                    new PIC.NonVisualPictureDrawingProperties()),
                new PIC.BlipFill(new A.Blip { Embed = relationship }, new A.Stretch(new A.FillRectangle())),
                new PIC.ShapeProperties(
                    new A.Transform2D(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = width, Cy = height }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
        { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" });

    private static W.Table TableElement(Table source)
    {
        int columns = 0;
        foreach (IReadOnlyList<string> row in source.Rows)
        {
            columns = Math.Max(columns, row.Count);
        }
        columns = Math.Max(1, columns);
        int total = PageWidth - 2 * Margin;
        var table = new W.Table(new W.TableProperties(
            new W.TableStyle { Val = TableStyle },
            new W.TableWidth { Width = "5000", Type = W.TableWidthUnitValues.Pct },
            new W.TableLook { Val = "04A0" }));
        var grid = new W.TableGrid();
        for (int c = 0; c < columns; c++)
        {
            grid.AppendChild(new W.GridColumn { Width = (total / columns).ToString(CultureInfo.InvariantCulture) });
        }
        table.AppendChild(grid);
        foreach (IReadOnlyList<string> row in source.Rows)
        {
            var tableRow = new W.TableRow();
            for (int c = 0; c < columns; c++)
            {
                string text = c < row.Count ? row[c] : string.Empty;
                var cell = new W.TableCell(
                    new W.TableCellProperties(new W.TableCellWidth
                    {
                        Width = (total / columns).ToString(CultureInfo.InvariantCulture), Type = W.TableWidthUnitValues.Dxa,
                    }),
                    new W.Paragraph(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" }),
                                    new W.Run(TextElement(text))));
                tableRow.AppendChild(cell);
            }
            table.AppendChild(tableRow);
        }
        return table;
    }
}
