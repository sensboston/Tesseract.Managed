// The document model of the Reader sample. It is the contract between the builder, the exporters and the application.
using System.Collections.Generic;

namespace Tesseract.Managed.Reader.Document;

/// <summary>A recognized document: the reflowed flow for export and the page-level view for the viewer.</summary>
public sealed record Book(string Title, IReadOnlyList<string> Languages, IReadOnlyList<Section> Sections, IReadOnlyList<Page> Pages);

/// <summary>The page-level view: the blocks of one page in reading order, in the pixels of the page image.</summary>
public sealed record Page(int Index, int Width, int Height, int Dpi, IReadOnlyList<Block> Blocks);

/// <summary>The reflowed flow: a title (the level 1 heading that opened the section) and the blocks that follow it.</summary>
public sealed record Section(string? Title, IReadOnlyList<Block> Blocks);

/// <summary>A block of a page.</summary>
public abstract record Block(int PageIndex, Rect Bounds);

/// <summary>A paragraph of text.</summary>
public sealed record Paragraph(int PageIndex, Rect Bounds, ParagraphStyle Style, IReadOnlyList<Span> Spans) : Block(PageIndex, Bounds);

/// <summary>A picture cropped from the page image, as PNG.</summary>
public sealed record Picture(int PageIndex, Rect Bounds, byte[] Png, int PixelWidth, int PixelHeight, string? Caption) : Block(PageIndex, Bounds);

/// <summary>A table: the cell texts by row.</summary>
public sealed record Table(int PageIndex, Rect Bounds, IReadOnlyList<IReadOnlyList<string>> Rows) : Block(PageIndex, Bounds);

/// <summary>A run of text with one formatting.</summary>
public sealed record Span(string Text, bool Bold, bool Italic, float? SizePt, string? Language);

/// <summary>The style of a paragraph.</summary>
public sealed record ParagraphStyle(int HeadingLevel /*0 = body, 1..3*/, Alignment Alignment, bool FirstLineIndent);

/// <summary>The alignment of a paragraph.</summary>
public enum Alignment { Left, Center, Right, Justify }

/// <summary>A rectangle in pixels of the page image.</summary>
public readonly record struct Rect(int Left, int Top, int Width, int Height);
