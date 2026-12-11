// The .NET facade (layer 2, M5.6 step B): the small value types of the result tree. No counterpart in upstream.
namespace Tesseract;

/// <summary>A rectangle in image pixels; the origin is the top left corner of the image.</summary>
/// <param name="Left">The x of the left edge.</param>
/// <param name="Top">The y of the top edge.</param>
/// <param name="Width">The width in pixels (right edge minus left edge of the iterator box).</param>
/// <param name="Height">The height in pixels (bottom edge minus top edge of the iterator box).</param>
public readonly record struct OcrRect(int Left, int Top, int Width, int Height)
{
    /// <summary>The x of the right edge (the value that the iterators give as right).</summary>
    public int Right => Left + Width;

    /// <summary>The y of the bottom edge (the value that the iterators give as bottom).</summary>
    public int Bottom => Top + Height;
}

/// <summary>A point in image pixels; the origin is the top left corner of the image.</summary>
/// <param name="X">The x coordinate.</param>
/// <param name="Y">The y coordinate.</param>
public readonly record struct OcrPoint(int X, int Y);

/// <summary>The baseline of a line or a word: the line that passes through two points. With vertical text it can be vertical.</summary>
/// <param name="Start">The first point.</param>
/// <param name="End">The second point.</param>
public readonly record struct OcrBaseline(OcrPoint Start, OcrPoint End);

/// <summary>The font attributes of a word (LTRResultIterator::WordFontAttributes).</summary>
/// <param name="Name">The font name; null if it is not known (the LSTM engine has no font names).</param>
/// <param name="IsBold">The word is bold.</param>
/// <param name="IsItalic">The word is italic.</param>
/// <param name="IsUnderlined">The word is underlined.</param>
/// <param name="IsMonospace">The font is monospace.</param>
/// <param name="IsSerif">The font has serifs.</param>
/// <param name="IsSmallCaps">The word is in small capitals.</param>
/// <param name="PointSize">The size in printer points (1/72 inch).</param>
/// <param name="FontId">The id of the font; -1 if there is none.</param>
public readonly record struct OcrFontAttributes(string? Name, bool IsBold, bool IsItalic, bool IsUnderlined,
                                                bool IsMonospace, bool IsSerif, bool IsSmallCaps, int PointSize,
                                                int FontId);
