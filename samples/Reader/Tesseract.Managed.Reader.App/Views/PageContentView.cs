using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tesseract.Managed.Reader.Document;
using Page = Tesseract.Managed.Reader.Document.Page;
using Paragraph = Tesseract.Managed.Reader.Document.Paragraph;
using Span = Tesseract.Managed.Reader.Document.Span;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// The recognized page as the book builder sees it (BookBuilder.BuildPage): the paragraphs with their headings, bold and
/// italic, the pictures cut out of the scan, and the tables, in reading order. It is what the exported book will hold.
/// </summary>
public sealed class PageContentView : ScrollViewer
{
    private readonly StackPanel blocks_ = new() { Spacing = 8, Margin = new Thickness(2, 2, 10, 2) };

    // The pictures and their share of the width of the text column on the page: a picture as wide as a quarter of the column
    // is a quarter of the panel wide, whatever the resolution of the scan.
    private readonly List<(Image Image, double Share)> pictures_ = new();

    // A ScrollViewer subclass must ask for the theme of ScrollViewer, or it gets no working scroll presenter.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public PageContentView()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Content = blocks_;
        SizeChanged += (_, _) => SizePictures();
    }

    private void SizePictures()
    {
        double width = Math.Max(0, Bounds.Width - blocks_.Margin.Left - blocks_.Margin.Right - 4);
        foreach ((Image image, double share) in pictures_)
        {
            image.Width = Math.Max(16, share * width);
        }
    }

    /// <summary>
    /// Shows a page; null shows nothing. A new page starts at the top; <paramref name="keepScroll"/> keeps the place in the text
    /// (the same page again, now with its pictures).
    /// </summary>
    public void Show(Page? page, bool keepScroll = false)
    {
        Vector offset = Offset;
        blocks_.Children.Clear();
        pictures_.Clear();
        ScrollToHome();
        if (page == null)
        {
            return;
        }
        // The width of the text column: the widest paragraph (the page itself if it has none).
        double column = page.Blocks.OfType<Paragraph>().Select(p => (double)p.Bounds.Width).DefaultIfEmpty(page.Width).Max();
        foreach (Block block in page.Blocks)
        {
            Control? control = block switch
            {
                Paragraph paragraph => ParagraphOf(paragraph),
                Picture picture => PictureOf(picture, Math.Min(1, picture.Bounds.Width / Math.Max(1, column))),
                Table table => TableOf(table),
                _ => null,
            };
            if (control != null)
            {
                blocks_.Children.Add(control);
            }
        }
        SizePictures();
        if (keepScroll)
        {
            Offset = offset;
        }
    }

    private static Control ParagraphOf(Paragraph paragraph)
    {
        var text = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = paragraph.Style.HeadingLevel switch { 1 => 20, 2 => 17, 3 => 15.5, _ => 14 },
            FontWeight = paragraph.Style.HeadingLevel > 0 ? FontWeight.SemiBold : FontWeight.Normal,
            TextAlignment = paragraph.Style.Alignment switch
            {
                Alignment.Center => TextAlignment.Center,
                Alignment.Right => TextAlignment.Right,
                Alignment.Justify => TextAlignment.Justify,
                _ => TextAlignment.Left,
            },
            Margin = new Thickness(0, paragraph.Style.HeadingLevel > 0 ? 6 : 0, 0, 0),
        };
        var inlines = new InlineCollection();
        foreach (Span span in paragraph.Spans)
        {
            var run = new Run(span.Text);
            if (span.Bold)
            {
                run.FontWeight = FontWeight.Bold;
            }
            if (span.Italic)
            {
                run.FontStyle = FontStyle.Italic;
            }
            inlines.Add(run);
        }
        text.Inlines = inlines;
        return text;
    }

    private Control PictureOf(Picture picture, double share)
    {
        var image = new Image
        {
            Source = new Bitmap(new MemoryStream(picture.Png)),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        pictures_.Add((image, share));
        if (string.IsNullOrWhiteSpace(picture.Caption))
        {
            return image;
        }
        return new StackPanel
        {
            Spacing = 4,
            Children =
            {
                image,
                new SelectableTextBlock
                {
                    Text = picture.Caption, FontStyle = FontStyle.Italic, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center,
                },
            },
        };
    }

    private static Control TableOf(Table table)
    {
        int columns = table.Rows.Count == 0 ? 0 : table.Rows.Max(r => r.Count);
        var grid = new Grid();
        for (int c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }
        IBrush line = new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80));
        for (int r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < table.Rows[r].Count; c++)
            {
                var cell = new Border
                {
                    BorderBrush = line,
                    BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1),
                    Padding = new Thickness(4, 2),
                    Child = new SelectableTextBlock { Text = table.Rows[r][c], TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return grid;
    }
}
