// The .NET facade (layer 2, M5.6 step B): the result tree. No counterpart in upstream. The tree is built once from the
// ResultIterator right after Recognize; the records hold no reference to the engine.
using System.Collections.Generic;
using Tesseract.CCMain;
using Tesseract.CCStruct;

namespace Tesseract;

/// <summary>The result of recognizing one image: the text, the tree of blocks down to symbols, and the requested outputs.</summary>
/// <param name="Text">The text of the page (TessBaseApi.GetUTF8Text).</param>
/// <param name="MeanConfidence">The mean word confidence, 0 to 100 (TessBaseApi.MeanTextConf).</param>
/// <param name="Blocks">The blocks in reading order.</param>
/// <param name="Width">The width of the input image in pixels.</param>
/// <param name="Height">The height of the input image in pixels.</param>
/// <param name="Resolution">The resolution in pixels per inch that the engine used; 0 or less if it is not known.</param>
public sealed record OcrPage(string Text, float MeanConfidence, IReadOnlyList<OcrBlock> Blocks, int Width, int Height,
                             int Resolution)
{
    /// <summary>The hOCR text, if <see cref="OcrOutputs.Hocr"/> was asked for; the same text as TessBaseApi.GetHOCRText.</summary>
    public string? Hocr { get; init; }

    /// <summary>The TSV text, if <see cref="OcrOutputs.Tsv"/> was asked for; the same as TessBaseApi.GetTSVText.</summary>
    public string? Tsv { get; init; }

    /// <summary>The ALTO XML, if <see cref="OcrOutputs.Alto"/> was asked for; the same as TessBaseApi.GetAltoText.</summary>
    public string? Alto { get; init; }

    /// <summary>The PAGE XML, if <see cref="OcrOutputs.Page"/> was asked for; the same as TessBaseApi.GetPAGEText.</summary>
    public string? PageXml { get; init; }

    /// <summary>The searchable PDF, if <see cref="OcrOutputs.Pdf"/> was asked for.</summary>
    public byte[]? Pdf { get; init; }
}

/// <summary>A block of the page: text, an image or a separator line.</summary>
/// <param name="Type">The type of the block. Blocks that are not text have no paragraphs.</param>
/// <param name="Bounds">The bounding box.</param>
/// <param name="Polygon">The outline of the block, or null if the layout analysis gave none.</param>
/// <param name="Orientation">The orientation of the text.</param>
/// <param name="Direction">The writing direction.</param>
/// <param name="LineOrder">The order of the text lines.</param>
/// <param name="Deskew">The angle in radians to turn the block anti-clockwise to make the text level.</param>
/// <param name="Paragraphs">The paragraphs in reading order.</param>
public sealed record OcrBlock(PolyBlockType Type, OcrRect Bounds, IReadOnlyList<OcrPoint>? Polygon,
                              Orientation Orientation, WritingDirection Direction, TextlineOrder LineOrder,
                              float Deskew, IReadOnlyList<OcrParagraph> Paragraphs);

/// <summary>A paragraph.</summary>
/// <param name="Bounds">The bounding box.</param>
/// <param name="Justification">The justification of the paragraph.</param>
/// <param name="IsListItem">The paragraph is a list item.</param>
/// <param name="Lines">The text lines.</param>
public sealed record OcrParagraph(OcrRect Bounds, ParagraphJustification Justification, bool IsListItem,
                                  IReadOnlyList<OcrLine> Lines);

/// <summary>A text line.</summary>
/// <param name="Text">The text of the line without the line break.</param>
/// <param name="Bounds">The bounding box.</param>
/// <param name="Baseline">The baseline.</param>
/// <param name="Confidence">The confidence, 0 to 100.</param>
/// <param name="Words">The words.</param>
public sealed record OcrLine(string Text, OcrRect Bounds, OcrBaseline Baseline, float Confidence,
                             IReadOnlyList<OcrWord> Words);

/// <summary>A word.</summary>
/// <param name="Text">The text of the word.</param>
/// <param name="Bounds">The bounding box.</param>
/// <param name="Confidence">The confidence, 0 to 100.</param>
/// <param name="Language">The language that recognized the word; null if it is not known.</param>
/// <param name="IsFromDictionary">The word is in the dictionary.</param>
/// <param name="IsNumeric">The word is a number.</param>
/// <param name="Font">The font attributes.</param>
/// <param name="Symbols">The symbols (characters) of the word.</param>
public sealed record OcrWord(string Text, OcrRect Bounds, float Confidence, string? Language, bool IsFromDictionary,
                             bool IsNumeric, OcrFontAttributes Font, IReadOnlyList<OcrSymbol> Symbols);

/// <summary>A symbol: one character, or one grapheme of a script that joins characters.</summary>
/// <param name="Text">The text of the symbol.</param>
/// <param name="Bounds">The bounding box.</param>
/// <param name="Confidence">The confidence, 0 to 100.</param>
/// <param name="IsSuperscript">The symbol is a superscript.</param>
/// <param name="IsSubscript">The symbol is a subscript.</param>
/// <param name="IsDropcap">The symbol is a drop cap.</param>
/// <param name="Choices">The choices (text and confidence) with the best one first; null unless <see cref="OcrOptions.SymbolChoices"/> is set.</param>
public sealed record OcrSymbol(string Text, OcrRect Bounds, float Confidence, bool IsSuperscript, bool IsSubscript,
                               bool IsDropcap, IReadOnlyList<(string Text, float Confidence)>? Choices);
