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

    public PageContentView()
    {
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Content = blocks_;
    }

    /// <summary>Shows a page; null shows nothing.</summary>
    public void Show(Page? page)
    {
        blocks_.Children.Clear();
        ScrollToHome();
        if (page == null)
        {
            return;
        }
        foreach (Block block in page.Blocks)
        {
            Control? control = block switch
            {
                Paragraph paragraph => ParagraphOf(paragraph),
                Picture picture => PictureOf(picture),
                Table table => TableOf(table),
                _ => null,
            };
            if (control != null)
            {
                blocks_.Children.Add(control);
            }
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

    private static Control PictureOf(Picture picture)
    {
        var image = new Image
        {
            Source = new Bitmap(new MemoryStream(picture.Png)),
            Stretch = Stretch.Uniform,
            // Not larger than the scan has it, and never wider than the panel.
            MaxWidth = picture.PixelWidth,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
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
