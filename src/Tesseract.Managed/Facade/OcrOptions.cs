// The .NET facade (layer 2, M5.6 step B): the options of an engine. No counterpart in upstream.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Tesseract.CCMain;

namespace Tesseract;

/// <summary>The outputs that an engine produces at recognition time, besides the result tree.</summary>
[Flags]
public enum OcrOutputs
{
    /// <summary>No extra output. The plain text and the tree are always in the page.</summary>
    None = 0,

    /// <summary>The plain text (always present in <see cref="OcrPage.Text"/>; the flag is for symmetry).</summary>
    Text = 1,

    /// <summary>hOCR, <see cref="OcrPage.Hocr"/>.</summary>
    Hocr = 2,

    /// <summary>TSV, <see cref="OcrPage.Tsv"/>.</summary>
    Tsv = 4,

    /// <summary>ALTO XML, <see cref="OcrPage.Alto"/>.</summary>
    Alto = 8,

    /// <summary>PAGE XML, <see cref="OcrPage.PageXml"/>.</summary>
    Page = 16,

    /// <summary>A searchable PDF with the page image, <see cref="OcrPage.Pdf"/>.</summary>
    Pdf = 32,
}

/// <summary>The options of an <see cref="OcrEngine"/> or an <see cref="OcrEnginePool"/>. Immutable.</summary>
public sealed record OcrOptions
{
    private static readonly IReadOnlyDictionary<string, string> NoVariables =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    /// <summary>The page segmentation mode. The default is PSM_AUTO (automatic layout analysis).</summary>
    public PageSegMode PageSegMode { get; init; } = PageSegMode.PSM_AUTO;

    /// <summary>The outputs to produce at recognition time. The default is the text only.</summary>
    public OcrOutputs Outputs { get; init; } = OcrOutputs.Text;

    /// <summary>
    /// Parameters to set when the engine starts (the variables of Init), by name. A value for tessedit_pageseg_mode wins
    /// over <see cref="PageSegMode"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = NoVariables;

    /// <summary>Recognize this part of the image only (SetRectangle); null for the whole image.</summary>
    public OcrRect? Region { get; init; }

    /// <summary>The resolution of the image in pixels per inch (SetSourceResolution); null to use the one of the image.</summary>
    public int? SourceResolution { get; init; }

    /// <summary>
    /// Enhanced mode: the resolution (pixels per inch) to recognize at. An image of a higher resolution is recognized on a
    /// copy reduced by the integer factor that brings it closest to this value without going below 80% of it (with 300:
    /// 600 ppi gives 300, 500 gives 250, 400 stays as it is, 1200 gives 300). Text, boxes, hOCR, TSV, ALTO, PAGE and the
    /// PDF image stay in the coordinates and the resolution of the given image. null (the default) keeps the image as it is,
    /// and the results equal those of Tesseract. Not applied with <see cref="Region"/> or to raw pixels given without a
    /// resolution. On 500 and 600 ppi book scans 300 was a quarter to a third faster and had fewer errors.
    /// </summary>
    public int? WorkingResolution { get; init; }

    /// <summary>
    /// Enhanced mode: recognize a grey copy of the page whose background is plain white, without the dust and specks of
    /// the paper (dark spots up to 2 pixels at 300 ppi; periods and the dots of letters stay). Halftone pictures are left
    /// as they are. Boxes and the outputs stay in the coordinates of the given image; the PDF keeps the given image. false
    /// (the default) keeps the image as it is. Not applied to raw pixels given without a resolution. On scans of old books
    /// it removed stray quotes and apostrophes and brought back text that the layout had lost.
    /// </summary>
    public bool CleanBackground { get; init; }

    /// <summary>
    /// Enhanced mode: judge noise by the recognition instead of by the shapes of the layout. The layout keeps the rows that
    /// look like noise (the parameter textord_noise_rejrows is off unless <see cref="Variables"/> sets it), and after the
    /// recognition a line whose confidence is below 40 is dropped unless it belongs to a block of flowing text with at least
    /// three lines, and a word that is only vertical bars (a rule of a table read as text) is dropped. On book pages this
    /// brought back running heads that the layout had taken for noise and dropped the text read from drawings, table rules
    /// and pictures. false (the default) keeps every line, as Tesseract does.
    /// </summary>
    public bool DropUnreliableLines { get; init; }

    /// <summary>
    /// Enhanced mode: on a page of two columns, give the blocks of text in the order of reading: down the left column and
    /// then down the right one, within the bands that headings and the running head and foot divide the page into.
    /// Tesseract orders the blocks by the sets of columns that its layout found; next to a picture that spans both columns
    /// that put the top of the right column before the rest of the left one. Pages without two columns are left as they
    /// are. false (the default) keeps the order of Tesseract.
    /// </summary>
    public bool ColumnReadingOrder { get; init; }

    /// <summary>
    /// The options of the enhanced mode: <see cref="WorkingResolution"/> 300, <see cref="CleanBackground"/>,
    /// <see cref="DropUnreliableLines"/> and <see cref="ColumnReadingOrder"/>. The results differ from those of Tesseract; they are chosen by the error rate and
    /// the time on a corpus of book pages.
    /// </summary>
    public static OcrOptions Enhanced { get; } = new OcrOptions
    {
        WorkingResolution = 300,
        CleanBackground = true,
        DropUnreliableLines = true,
        ColumnReadingOrder = true,
    };

    /// <summary>
    /// Collect the alternative choices of every symbol (<see cref="OcrSymbol.Choices"/>). The engine sets the parameter
    /// lstm_choice_mode to 2 unless <see cref="Variables"/> has a value for it; each symbol costs one ChoiceIterator, and the
    /// hOCR text gets the choices too.
    /// </summary>
    public bool SymbolChoices { get; init; }

    /// <summary>
    /// The limits for untrusted input: the size of the image and of the encoded image, the time for a page and the number of
    /// pages (the model limit applies at <see cref="OcrModel"/> load). The default is <see cref="OcrLimits.Default"/>; use
    /// <see cref="OcrLimits.None"/> for trusted input. They are on the options, not on the engine, so that an
    /// <see cref="OcrEnginePool"/> gives them to all of its engines.
    /// </summary>
    public OcrLimits Limits { get; init; } = OcrLimits.Default;
}
