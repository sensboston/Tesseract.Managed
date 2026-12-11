// Port of Tesseract 5.5.5 src/api/pdfrenderer.cpp (TessPDFRenderer) and of the PDF constructors of
// include/tesseract/renderer.h (M5.3): a PDF with an invisible text layer over the page image (textonly false) or
// with the text layer only (textonly true).
//
// Ported: the constructor, BeginDocumentHandler (catalog, the reserved pages object, the Type0 and CIDFontType2
// fonts, the CIDToGIDMap, the ToUnicode CMap, the font descriptor and the font file), AddImageHandler (page, contents
// and image objects), EndDocumentHandler (pages object, info, xref table and trailer), GetPDFTextObjects (the position
// of words and lines, the baseline projection, the slope, the font size and the horizontal stretch of words, the text
// as UTF-16BE), imageToPDFObj (the image dictionary for the encodings Flate, JPEG, G4 and JPEG 2000), the object
// offsets and the number formatting of the C++ streams (prec, and %g with 8 significant digits).
//
// Not ported, and why:
// - The debug output of upstream: DEBUG_PDF line breaks in the content streams, NO_PDF_COMPRESSION (the uncompressed
//   objects of debug builds), the \"Cannot open file\" message of debug builds, and the tprintf of the invalid code
//   points (TessLog.TPrintf, which is off by default). The streams are always compressed, as in a release build.
// - The compressed streams use System.IO.Compression.ZLibStream (CompressionLevel.Optimal). Upstream uses zlib level 6.
//   The compressed bytes can differ, so the PDF bytes are not identical; the decompressed streams are compared.
// - The input file name is passed to GenerateCIDataForPdf only when it is not empty; an empty name is null here. An
//   empty name has no file format in leptonica either, so both take the path of the Pix.
// - pixCopy of the input format and the alpha channel removal of PNG input (baseapi.cpp: SetImage): see BaseApi.cs.
//
// Notes on fidelity:
// - Math.Round is used with MidpointRounding.AwayFromZero, as C round(). Sine, cosine and atan2 are the CORE-MATH
//   ports (CoreMath), Math.Sqrt is exact.
// - The C++ streams print doubles with 8 significant digits (%g) and fixed numbers with two decimals (%.2f). FormatG8
//   and the \"F2\" format reproduce them; all numbers of the text layer go through prec(), so they have three decimals.
// - The recognition: AddImageHandler needs the recognition results. Upstream calls Recognize when page_res_ is null or
//   recognition_done_ is false. recognition_done_ is private in BaseApi, so this port calls GetUTF8TextBytes, whose
//   guard (BaseApi.cs: !recognition_done_) runs Recognize in the same case; the result is used only as that check.
// - Strings are written one byte per character (ISO 8859-1), as the C++ strings of upstream are bytes; the header
//   contains the bytes 0xDE 0xAD 0xBE 0xEB.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract;

/// <summary>
/// Renders the results as a PDF with an invisible text layer (renderer.h: TessPDFRenderer). With textonly false the page
/// image is added as the image object of the page.
/// </summary>
public sealed class TessPDFRenderer : TessResultRenderer
{
    // pdfrenderer.cpp: kCharWidth. If the font is 10 pts, nominal character width is 5 pts.
    private const int kCharWidth = 2;

    private readonly string datadir_;
    private readonly bool textonly_;
    private int obj_;
    private readonly List<long> offsets_ = new List<long>();
    private readonly List<int> pages_ = new List<int>();

    /// <summary>Writes to the file outputbase + ".pdf" (pdfrenderer.cpp: TessPDFRenderer::TessPDFRenderer).</summary>
    /// <param name="outputbase">The name of the output file without the extension.</param>
    /// <param name="datadir">The data directory; a file pdf.ttf in it is the font of the PDF, otherwise the built-in font.</param>
    /// <param name="textonly">True for the text layer only, without the page image.</param>
    public TessPDFRenderer(string outputbase, string datadir, bool textonly)
        : base(outputbase, "pdf")
    {
        ArgumentNullException.ThrowIfNull(datadir);
        datadir_ = datadir;
        obj_ = 0;
        textonly_ = textonly;
        offsets_.Add(0);
    }

    /// <summary>Writes to a stream (pdfrenderer.cpp: TessPDFRenderer::TessPDFRenderer).</summary>
    /// <param name="output">The stream, which must be writable.</param>
    /// <param name="datadir">The data directory; a file pdf.ttf in it is the font of the PDF, otherwise the built-in font.</param>
    /// <param name="textonly">True for the text layer only, without the page image.</param>
    /// <param name="leaveOpen">If true, Dispose does not close the stream.</param>
    public TessPDFRenderer(Stream output, string datadir, bool textonly, bool leaveOpen)
        : base(output, "pdf", leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(datadir);
        datadir_ = datadir;
        obj_ = 0;
        textonly_ = textonly;
        offsets_.Add(0);
    }

    /// <summary>Writes to a buffer in memory; GetOutputBytes returns the PDF (pdfrenderer.cpp: TessPDFRenderer::TessPDFRenderer).</summary>
    /// <param name="datadir">The data directory; a file pdf.ttf in it is the font of the PDF, otherwise the built-in font.</param>
    /// <param name="textonly">True for the text layer only, without the page image.</param>
    public TessPDFRenderer(string datadir, bool textonly)
        : base("pdf")
    {
        ArgumentNullException.ThrowIfNull(datadir);
        datadir_ = datadir;
        obj_ = 0;
        textonly_ = textonly;
        offsets_.Add(0);
    }

    // pdfrenderer.cpp: TessPDFRenderer::AppendPDFObjectDIY. Records the offset of the next object.
    private void AppendPDFObjectDIY(long objectsize)
    {
        offsets_.Add(objectsize + offsets_[offsets_.Count - 1]);
        obj_++;
    }

    // pdfrenderer.cpp: TessPDFRenderer::AppendPDFObject. The text is written one byte per character.
    private void AppendPDFObject(string data)
    {
        AppendPDFObjectDIY(Encoding.Latin1.GetByteCount(data));
        AppendLatin1(data);
    }

    // Writes the text one byte per character and returns the number of bytes (renderer.h: AppendData of a string_view).
    private int AppendLatin1(string s)
    {
        byte[] data = Encoding.Latin1.GetBytes(s);
        AppendData(data, data.Length);
        return data.Length;
    }

    // Writes binary data and returns its size (renderer.h: AppendData).
    private int AppendBinary(byte[] data)
    {
        AppendData(data, data.Length);
        return data.Length;
    }

    // Integers in the invariant culture, as the C locale of the C++ streams.
    private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);

    // pdfrenderer.cpp: prec. Rounds to three decimals (half away from zero) and returns +0 for zero (-0 is not printed).
    internal static double Prec(double x)
    {
        double kPrecision = 1000.0;
        double a = Math.Round(x * kPrecision, MidpointRounding.AwayFromZero) / kPrecision;
        if (a == 0)
        {
            return 0.0;
        }
        return a;
    }

    // The text of prec(x) as the C++ stream prints it.
    private static string PrecText(double x) => FormatG8(Prec(x));

    // iostream default output of a double (printf %.8g): 8 significant digits, trailing zeros removed, scientific
    // notation for exponents below -4 or from 8 on. Used by the PDF text layer, which prints doubles this way.
    internal static string FormatG8(double value)
    {
        const int precision = 8;
        if (value == 0)
        {
            return double.IsNegative(value) ? "-0" : "0";
        }
        string e = value.ToString("E" + (precision - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        int ePos = e.IndexOf('E');
        int exponent = int.Parse(e.Substring(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        if (exponent < -4 || exponent >= precision)
        {
            string mantissa = TrimFraction(e.Substring(0, ePos));
            string digits = Math.Abs(exponent).ToString("D2", CultureInfo.InvariantCulture);
            return mantissa + "e" + (exponent < 0 ? "-" : "+") + digits;
        }
        string fixedText = value.ToString("F" + (precision - 1 - exponent).ToString(CultureInfo.InvariantCulture),
                                          CultureInfo.InvariantCulture);
        return TrimFraction(fixedText);
    }

    // Removes the trailing zeros of the fraction and the decimal point when no fraction is left.
    private static string TrimFraction(string text)
    {
        if (text.IndexOf('.') < 0)
        {
            return text;
        }
        string trimmed = text.TrimEnd('0');
        if (trimmed.EndsWith('.'))
        {
            trimmed = trimmed.Substring(0, trimmed.Length - 1);
        }
        return trimmed;
    }

    // pdfrenderer.cpp: dist2 (the squared distance, computed in int as in C++).
    private static long Dist2(int x1, int y1, int x2, int y2)
    {
        return (x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1);
    }

    // pdfrenderer.cpp: GetWordBaseline. Viewers like evince get confused when the baseline wanders, so every word is
    // projected onto the straight line of its text line. The word baseline is returned in reading order, in PDF points.
    private static void GetWordBaseline(WritingDirection writing_direction, int ppi, int height, int word_x1,
                                        int word_y1, int word_x2, int word_y2, int line_x1, int line_y1, int line_x2,
                                        int line_y2, out double x0, out double y0, out double length)
    {
        if (writing_direction == WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT)
        {
            int tmp_x = word_x1;
            word_x1 = word_x2;
            word_x2 = tmp_x;
            int tmp_y = word_y1;
            word_y1 = word_y2;
            word_y2 = tmp_y;
        }
        double word_length;
        double x;
        double y;
        {
            double l2 = Dist2(line_x1, line_y1, line_x2, line_y2);
            if (l2 == 0)
            {
                x = line_x1;
                y = line_y1;
            }
            else
            {
                int px = word_x1;
                int py = word_y1;
                double t = ((px - line_x2) * (line_x2 - line_x1) + (py - line_y2) * (line_y2 - line_y1)) / l2;
                x = line_x2 + t * (line_x2 - line_x1);
                y = line_y2 + t * (line_y2 - line_y1);
            }
            word_length = Math.Sqrt((double)Dist2(word_x1, word_y1, word_x2, word_y2));
            word_length = word_length * 72.0 / ppi;
            x = x * 72 / ppi;
            y = height - (y * 72.0 / ppi);
        }
        x0 = x;
        y0 = y;
        length = word_length;
    }

    // pdfrenderer.cpp: AffineMatrix. The matrix that sets the coordinate system of the text: a rotation by the angle of
    // the line, reflected over the Y axis for right-to-left text. The arguments are updated only for the cases that set them.
    private static void AffineMatrix(WritingDirection writing_direction, int line_x1, int line_y1, int line_x2,
                                     int line_y2, ref double a, ref double b, ref double c, ref double d)
    {
        double theta = CoreMath.Atan2((double)(line_y1 - line_y2), (double)(line_x2 - line_x1));
        a = CoreMath.Cos(theta);
        b = CoreMath.Sin(theta);
        c = -CoreMath.Sin(theta);
        d = CoreMath.Cos(theta);
        switch (writing_direction)
        {
            case WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT:
                a = -a;
                b = -b;
                break;
            case WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM:
                // TODO(jbreiden) Consider using the vertical PDF writing mode.
                break;
            default:
                break;
        }
    }

    // pdfrenderer.cpp: ClipBaseline. Small tilts are clipped to a flat baseline, which the PDF viewers select better.
    private static void ClipBaseline(int ppi, int x1, int y1, int x2, int y2, out int line_x1, out int line_y1,
                                     out int line_x2, out int line_y2)
    {
        line_x1 = x1;
        line_y1 = y1;
        line_x2 = x2;
        line_y2 = y2;
        int rise = Math.Abs(y2 - y1) * 72;
        int run = Math.Abs(x2 - x1) * 72;
        if (rise < 2 * ppi && 2 * ppi < run)
        {
            line_y1 = (y1 + y2) / 2;
            line_y2 = line_y1;
        }
    }

    // pdfrenderer.cpp: CodepointToUtf16be. The UTF-16BE hex digits of a code point, or null for an invalid code point
    // (upstream returns false).
    internal static string? CodepointToUtf16be(int code)
    {
        if ((code > 0xD7FF && code < 0xE000) || code > 0x10FFFF)
        {
            TessLog.TPrintf("Dropping invalid codepoint " + Num(code) + "\n");
            return null;
        }
        if (code < 0x10000)
        {
            return code.ToString("X4", CultureInfo.InvariantCulture);
        }
        int a = code - 0x010000;
        int high_surrogate = (0x03FF & (a >> 10)) + 0xD800;
        int low_surrogate = (0x03FF & a) + 0xDC00;
        return high_surrogate.ToString("X4", CultureInfo.InvariantCulture) +
               low_surrogate.ToString("X4", CultureInfo.InvariantCulture);
    }

    // baseapi.cpp: TessBaseAPI::GetSourceYResolution. The resolution of the image, or -1 without an image.
    private static int SourceYResolution(TessBaseApi api)
    {
        return api.Thresholder == null ? -1 : api.Thresholder.GetOutputYResolution();
    }

    // pdfrenderer.cpp: TessPDFRenderer::GetPDFTextObjects. The content stream of the page: the image placement (unless
    // textonly) and the text objects of the text blocks, with invisible ink (render mode 3).
    private string GetPDFTextObjects(TessBaseApi api, double width, double height)
    {
        double ppi = SourceYResolution(api);

        // These initial conditions are all arbitrary and will be overwritten
        double old_x = 0.0;
        double old_y = 0.0;
        int old_fontsize = 0;
        WritingDirection old_writing_direction = WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT;
        bool new_block = true;
        int fontsize = 0;
        double a = 1;
        double b = 0;
        double c = 0;
        double d = 1;

        var pdf_str = new StringBuilder();

        // TODO(jbreiden) This marries the text and image together.
        // Slightly cleaner from an abstraction standpoint if this were to
        // live inside a separate text object.
        pdf_str.Append("q ").Append(PrecText(width)).Append(" 0 0 ").Append(PrecText(height)).Append(" 0 0 cm");
        if (!textonly_)
        {
            pdf_str.Append(" /Im1 Do");
        }
        pdf_str.Append(" Q\n");

        int line_x1 = 0;
        int line_y1 = 0;
        int line_x2 = 0;
        int line_y2 = 0;

        // The iterator of the results; the caller has recognized the image.
        ResultIterator res_it = api.GetIterator()!;
        while (!res_it.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_BLOCK))
            {
                PolyBlockType block_type = res_it.BlockType();
                if (!PolyBlockTypes.PTIsTextType(block_type))
                {
                    // ignore non-text blocks
                    res_it.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                }
                pdf_str.Append("BT\n3 Tr"); // Begin text object, use invisible ink
                old_fontsize = 0;           // Every block will declare its fontsize
                new_block = true;           // Every block will declare its affine matrix
            }

            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                res_it.Baseline(PageIteratorLevel.RIL_TEXTLINE, out int x1, out int y1, out int x2, out int y2);
                ClipBaseline((int)ppi, x1, y1, x2, y2, out line_x1, out line_y1, out line_x2, out line_y2);
            }

            if (res_it.Empty(PageIteratorLevel.RIL_WORD))
            {
                res_it.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }

            // Writing direction changes at a per-word granularity
            WritingDirection writing_direction;
            {
                Orientation orientation;
                TextlineOrder textline_order;
                float deskew_angle;
                res_it.Orientation(out orientation, out writing_direction, out textline_order, out deskew_angle);
                if (writing_direction != WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM)
                {
                    switch (res_it.WordDirection())
                    {
                        case StrongScriptDirection.DIR_LEFT_TO_RIGHT:
                            writing_direction = WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT;
                            break;
                        case StrongScriptDirection.DIR_RIGHT_TO_LEFT:
                            writing_direction = WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT;
                            break;
                        default:
                            writing_direction = old_writing_direction;
                            break;
                    }
                }
            }

            // Where is word origin and how long is it?
            double x;
            double y;
            double word_length;
            {
                int word_x1;
                int word_y1;
                int word_x2;
                int word_y2;
                res_it.Baseline(PageIteratorLevel.RIL_WORD, out word_x1, out word_y1, out word_x2, out word_y2);
                GetWordBaseline(writing_direction, (int)ppi, (int)height, word_x1, word_y1, word_x2, word_y2, line_x1,
                                line_y1, line_x2, line_y2, out x, out y, out word_length);
            }

            if (writing_direction != old_writing_direction || new_block)
            {
                AffineMatrix(writing_direction, line_x1, line_y1, line_x2, line_y2, ref a, ref b, ref c, ref d);
                pdf_str.Append(' ').Append(PrecText(a)) // This affine matrix
                    .Append(' ').Append(PrecText(b)) // sets the coordinate
                    .Append(' ').Append(PrecText(c)) // system for all
                    .Append(' ').Append(PrecText(d)) // text that follows.
                    .Append(' ').Append(PrecText(x))
                    .Append(' ').Append(PrecText(y))
                    .Append(" Tm "); // Place cursor absolutely
                new_block = false;
            }
            else
            {
                double dx = x - old_x;
                double dy = y - old_y;
                pdf_str.Append(' ').Append(PrecText(dx * a + dy * b)).Append(' ').Append(PrecText(dx * c + dy * d))
                    .Append(" Td "); // Relative moveto
            }
            old_x = x;
            old_y = y;
            old_writing_direction = writing_direction;

            // Adjust font size on a per word granularity. Pay attention to
            // fontsize, old_fontsize, and pdf_str. We've found that for
            // in Arabic, Tesseract will happily return a fontsize of zero,
            // so we make up a default number to protect ourselves.
            {
                res_it.WordFontAttributes(out bool bold, out bool italic, out bool underlined, out bool monospace,
                                          out bool serif, out bool smallcaps, out fontsize, out int font_id);
                const int kDefaultFontsize = 8;
                if (fontsize <= 0)
                {
                    fontsize = kDefaultFontsize;
                }
                if (fontsize != old_fontsize)
                {
                    pdf_str.Append("/f-0-0 ").Append(Num(fontsize)).Append(" Tf ");
                    old_fontsize = fontsize;
                }
            }

            bool last_word_in_line = res_it.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_WORD);
            bool last_word_in_block = res_it.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_WORD);
            var pdf_word = new StringBuilder();
            int pdf_word_len = 0;
            do
            {
                byte[]? grapheme = res_it.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (grapheme != null && grapheme.Length > 0 && grapheme[0] != 0)
                {
                    int[] unicodes = UNICHAR.UTF8ToUTF32(grapheme);
                    foreach (int code in unicodes)
                    {
                        string? utf16 = CodepointToUtf16be(code);
                        if (utf16 != null)
                        {
                            pdf_word.Append(utf16);
                            pdf_word_len++;
                        }
                    }
                }
                res_it.Next(PageIteratorLevel.RIL_SYMBOL);
            } while (!res_it.Empty(PageIteratorLevel.RIL_BLOCK) && !res_it.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));
            if (res_it.IsAtBeginningOf(PageIteratorLevel.RIL_WORD))
            {
                pdf_word.Append("0020");
            }
            if (word_length > 0 && pdf_word_len > 0)
            {
                double h_stretch = kCharWidth * Prec(100.0 * word_length / (fontsize * pdf_word_len));
                pdf_str.Append(FormatG8(h_stretch)).Append(" Tz"); // horizontal stretch
                pdf_str.Append(" [ <").Append(pdf_word.ToString()) // UTF-16BE representation
                    .Append("> ] TJ"); // show the text
            }
            if (last_word_in_line)
            {
                pdf_str.Append(" \n");
            }
            if (last_word_in_block)
            {
                pdf_str.Append("ET\n"); // end the text object
            }
        }
        return pdf_str.ToString();
    }

    // pdfrenderer.cpp: TessPDFRenderer::BeginDocumentHandler. The catalog, the fonts and their objects, and the
    // reserved object 2 for the pages, which EndDocumentHandler writes.
    /// <inheritdoc />
    protected override bool BeginDocumentHandler()
    {
        AppendPDFObject("%PDF-1.5\n%\u00DE\u00AD\u00BE\u00EB\n");

        // CATALOG
        AppendPDFObject(
            "1 0 obj\n" +
            "<<\n" +
            "  /Type /Catalog\n" +
            "  /Pages 2 0 R\n" +
            ">>\nendobj\n");

        // We are reserving object #2 for the /Pages
        // object, which I am going to create and write
        // at the end of the PDF file.
        AppendPDFObject(string.Empty);

        // TYPE0 FONT
        AppendPDFObject(
            "3 0 obj\n" +
            "<<\n" +
            "  /BaseFont /GlyphLessFont\n" +
            "  /DescendantFonts [ 4 0 R ]\n" + // CIDFontType2 font
            "  /Encoding /Identity-H\n" +
            "  /Subtype /Type0\n" +
            "  /ToUnicode 6 0 R\n" + // ToUnicode
            "  /Type /Font\n" +
            ">>\n" +
            "endobj\n");

        // CIDFONTTYPE2
        string cidFont =
            "4 0 obj\n" +
            "<<\n" +
            "  /BaseFont /GlyphLessFont\n" +
            "  /CIDToGIDMap 5 0 R\n" + // CIDToGIDMap
            "  /CIDSystemInfo\n" +
            "  <<\n" +
            "     /Ordering (Identity)\n" +
            "     /Registry (Adobe)\n" +
            "     /Supplement 0\n" +
            "  >>\n" +
            "  /FontDescriptor 7 0 R\n" + // Font descriptor
            "  /Subtype /CIDFontType2\n" +
            "  /Type /Font\n" +
            "  /DW " + Num(1000 / kCharWidth) + "\n" +
            ">>\n" +
            "endobj\n";
        AppendPDFObject(cidFont);

        // CIDTOGIDMAP
        const int kCIDToGIDMapSize = 2 * (1 << 16);
        byte[] cidtogidmap = new byte[kCIDToGIDMapSize];
        for (int i = 0; i < kCIDToGIDMapSize; i++)
        {
            cidtogidmap[i] = (byte)((i % 2) != 0 ? 1 : 0);
        }
        byte[] comp = ZlibCompress(cidtogidmap);
        string cidHeader =
            "5 0 obj\n" +
            "<<\n" +
            "  /Length " + Num(comp.Length) + " /Filter /FlateDecode\n" +
            ">>\n" +
            "stream\n";
        long objsize = AppendLatin1(cidHeader);
        objsize += AppendBinary(comp);
        objsize += AppendLatin1("endstream\n");
        objsize += AppendLatin1("endobj\n");
        AppendPDFObjectDIY(objsize);

        // TOUNICODE
        // The CID of a character is its UTF-16 code unit, so each code maps to
        // itself. A range may only increment the last byte of its destination
        // (ISO 32000-1, 9.10.3), so each value of the first byte needs its own
        // range, and a block must not have more than 100 ranges (Adobe Technical
        // Note #5014).
        byte[] tounicode = Encoding.Latin1.GetBytes(BuildToUnicode());
        comp = ZlibCompress(tounicode);
        string toUnicodeHeader =
            "6 0 obj\n" +
            "<< /Length " + Num(comp.Length) + " /Filter /FlateDecode >>\n" +
            "stream\n";
        objsize = AppendLatin1(toUnicodeHeader);
        objsize += AppendBinary(comp);
        objsize += AppendLatin1("endstream\n");
        objsize += AppendLatin1("endobj\n");
        AppendPDFObjectDIY(objsize);

        // FONT DESCRIPTOR
        string descriptor =
            "7 0 obj\n" +
            "<<\n" +
            "  /Ascent 1000\n" +
            "  /CapHeight 1000\n" +
            "  /Descent -1\n" + // Spec says must be negative
            "  /Flags 5\n" + // FixedPitch + Symbolic
            "  /FontBBox  [ 0 0 " + Num(1000 / kCharWidth) + " 1000 ]\n" +
            "  /FontFile2 8 0 R\n" +
            "  /FontName /GlyphLessFont\n" +
            "  /ItalicAngle 0\n" +
            "  /StemV 80\n" +
            "  /Type /FontDescriptor\n" +
            ">>\n" +
            "endobj\n";
        AppendPDFObject(descriptor);

        // FONTFILE2
        byte[] font = ReadFontFile();
        string fontHeader =
            "8 0 obj\n" +
            "<<\n" +
            "  /Length " + Num(font.Length) + "\n" +
            "  /Length1 " + Num(font.Length) + "\n" +
            ">>\n" +
            "stream\n";
        objsize = AppendLatin1(fontHeader);
        objsize += AppendBinary(font);
        objsize += AppendLatin1("endstream\n");
        objsize += AppendLatin1("endobj\n");
        AppendPDFObjectDIY(objsize);
        return true;
    }

    // pdfrenderer.cpp: TessPDFRenderer::BeginDocumentHandler (the font file). The file datadir/pdf.ttf when it exists
    // and is not empty, otherwise the built-in font of pdf_ttf.h.
    private byte[] ReadFontFile()
    {
        string path = datadir_ + "/pdf.ttf";
        try
        {
            if (File.Exists(path))
            {
                byte[] buffer = File.ReadAllBytes(path);
                if (buffer.Length > 0)
                {
                    return buffer;
                }
            }
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
        {
            // An unreadable file is the same as a missing one: the built-in font is used.
        }
        return PdfTtf.Data;
    }

    // pdfrenderer.cpp: TessPDFRenderer::BeginDocumentHandler (the ToUnicode CMap text).
    private static string BuildToUnicode()
    {
        var cmap = new StringBuilder();
        cmap.Append("/CIDInit /ProcSet findresource begin\n" +
                    "12 dict begin\n" +
                    "begincmap\n" +
                    "/CIDSystemInfo\n" +
                    "<<\n" +
                    "  /Registry (Adobe)\n" +
                    "  /Ordering (UCS)\n" +
                    "  /Supplement 0\n" +
                    ">> def\n" +
                    "/CMapName /Adobe-Identity-UCS def\n" +
                    "/CMapType 2 def\n" +
                    "1 begincodespacerange\n" +
                    "<0000> <FFFF>\n" +
                    "endcodespacerange\n");
        const int kNumRanges = 256;
        const int kMaxRangesPerBlock = 100;
        for (int first = 0; first < kNumRanges; first += kMaxRangesPerBlock)
        {
            int end = Math.Min(first + kMaxRangesPerBlock, kNumRanges);
            cmap.Append(Num(end - first)).Append(" beginbfrange\n");
            for (int high = first; high < end; high++)
            {
                string hex = high.ToString("X2", CultureInfo.InvariantCulture);
                cmap.Append('<').Append(hex).Append("00> <").Append(hex).Append("FF> <").Append(hex).Append("00>\n");
            }
            cmap.Append("endbfrange\n");
        }
        cmap.Append("endcmap\n" +
                    "CMapName currentdict /CMap defineresource pop\n" +
                    "end\n" +
                    "end\n");
        return cmap.ToString();
    }

    // pdfrenderer.cpp: TessPDFRenderer::imageToPDFObj. The image object for the page, or null if the image cannot be
    // encoded (upstream returns false).
    private static byte[]? ImageToPDFObj(Pix? pix, string? filename, int objnum, int jpg_quality)
    {
        if (filename == null && pix == null)
        {
            return null;
        }

        // l_generateCIDataForPdf returns an error code, which upstream checks together with the data.
        L_Compressed_Data? cid = null;
        int sad = LeptCompat.CallOrError(() => cid = PdfIo.GenerateCIDataForPdf(filename, pix, jpg_quality));
        if (sad != 0 || cid == null)
        {
            return null;
        }

        string group4 = string.Empty;
        string filter;
        switch (cid.Type)
        {
            case L.L_FLATE_ENCODE:
                filter = "/FlateDecode";
                break;
            case L.L_JPEG_ENCODE:
                filter = "/DCTDecode";
                break;
            case L.L_G4_ENCODE:
                filter = "/CCITTFaxDecode";
                group4 = "    /K -1\n";
                break;
            case L.L_JP2K_ENCODE:
                filter = "/JPXDecode";
                break;
            default:
                return null;
        }

        // Maybe someday we will accept RGBA but today is not that day.
        // It requires creating an /SMask for the alpha channel.
        // http://stackoverflow.com/questions/14220221
        string colorspace;
        if (cid.Ncolors > 0)
        {
            colorspace = "  /ColorSpace [ /Indexed /DeviceRGB " + Num(cid.Ncolors - 1) + " " +
                         (cid.CmapDataHex ?? string.Empty) + " ]\n";
        }
        else
        {
            switch (cid.Spp)
            {
                case 1:
                    // A 1-bit image read from a PNG file gets the inverted decode array (imageToPDFObj, IFF_PNG).
                    if (cid.Bps == 1 && pix != null && pix.InputFormat == L.IFF_PNG)
                    {
                        colorspace = "  /ColorSpace /DeviceGray\n  /Decode [1 0]\n";
                    }
                    else
                    {
                        colorspace = "  /ColorSpace /DeviceGray\n";
                    }
                    break;
                case 3:
                    colorspace = "  /ColorSpace /DeviceRGB\n";
                    break;
                default:
                    return null;
            }
        }

        int predictor = cid.Predictor != 0 ? 14 : 1;

        // IMAGE
        string b1 =
            Num(objnum) + " 0 obj\n" +
            "<<\n" +
            "  /Length " + Num(cid.NbytesComp) + "\n" +
            "  /Subtype /Image\n";
        string b2 =
            "  /Width " + Num(cid.W) + "\n" +
            "  /Height " + Num(cid.H) + "\n" +
            "  /BitsPerComponent " + Num(cid.Bps) + "\n" +
            "  /Filter " + filter + "\n" +
            "  /DecodeParms\n" +
            "  <<\n" +
            "    /Predictor " + Num(predictor) + "\n" +
            "    /Colors " + Num(cid.Spp) + "\n" +
            group4 + "    /Columns " + Num(cid.W) + "\n" +
            "    /BitsPerComponent " + Num(cid.Bps) + "\n" +
            "  >>\n" +
            ">>\n" +
            "stream\n";
        const string b3 = "endstream\nendobj\n";

        byte[] head = Encoding.Latin1.GetBytes(b1 + colorspace + b2);
        byte[] data = cid.DataComp ?? Array.Empty<byte>();
        byte[] tail = Encoding.Latin1.GetBytes(b3);
        var result = new byte[head.Length + data.Length + tail.Length];
        Buffer.BlockCopy(head, 0, result, 0, head.Length);
        Buffer.BlockCopy(data, 0, result, head.Length, data.Length);
        Buffer.BlockCopy(tail, 0, result, head.Length + data.Length, tail.Length);
        return result;
    }

    // pdfrenderer.cpp: TessPDFRenderer::AddImageHandler. The page, its contents and (unless textonly) its image.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        // The text layer needs the recognition results. Upstream calls Recognize here when they are missing. The
        // public text getter does that in the same cases (baseapi.cpp), so it is called for that effect.
        if (api.GetUTF8TextBytes() == null)
        {
            return false;
        }
        Pix? pix = api.Tess?.pix_original()?.Pix;
        string inputName = api.InputName;
        string? filename = string.IsNullOrEmpty(inputName) ? null : inputName;
        int ppi = SourceYResolution(api);
        if (pix == null || ppi <= 0)
        {
            return false;
        }
        double width = pix.Width * 72.0 / ppi;
        double height = pix.Height * 72.0 / ppi;

        string xobject = string.Empty;
        if (!textonly_)
        {
            xobject = "/XObject << /Im1 " + Num(obj_ + 2) + " 0 R >>\n";
        }

        // PAGE
        string page =
            Num(obj_) + " 0 obj\n" +
            "<<\n" +
            "  /Type /Page\n" +
            "  /Parent 2 0 R\n" + // Pages object
            "  /MediaBox [0 0 " + width.ToString("F2", CultureInfo.InvariantCulture) + " " +
            height.ToString("F2", CultureInfo.InvariantCulture) + "]\n" +
            "  /Contents " + Num(obj_ + 1) + " 0 R\n" + // Contents object
            "  /Resources\n" +
            "  <<\n" +
            "    " + xobject + // Image object
            "    /ProcSet [ /PDF /Text /ImageB /ImageI /ImageC ]\n" +
            "    /Font << /f-0-0 3 0 R >>\n" + // Type0 Font
            "  >>\n" +
            ">>\n" +
            "endobj\n";
        pages_.Add(obj_);
        AppendPDFObject(page);

        // CONTENTS
        string pdftext = GetPDFTextObjects(api, width, height);
        byte[] pdftextBytes = Encoding.Latin1.GetBytes(pdftext);
        byte[] comp_pdftext = ZlibCompress(pdftextBytes);
        string contentsHeader =
            Num(obj_) + " 0 obj\n" +
            "<<\n" +
            "  /Length " + Num(comp_pdftext.Length) + " /Filter /FlateDecode\n" +
            ">>\n" +
            "stream\n";
        long objsize = AppendLatin1(contentsHeader);
        objsize += AppendBinary(comp_pdftext);
        objsize += AppendLatin1("endstream\n");
        objsize += AppendLatin1("endobj\n");
        AppendPDFObjectDIY(objsize);

        if (!textonly_)
        {
            api.GetIntVariable("jpg_quality", out int jpg_quality);
            byte[]? pdf_object = ImageToPDFObj(pix, filename, obj_, jpg_quality);
            if (pdf_object == null)
            {
                return false;
            }
            AppendData(pdf_object, pdf_object.Length);
            AppendPDFObjectDIY(pdf_object.Length);
        }
        return true;
    }

    // pdfrenderer.cpp: TessPDFRenderer::EndDocumentHandler. Fills in the reserved pages object, then writes the info
    // object, the xref table and the trailer.
    /// <inheritdoc />
    protected override bool EndDocumentHandler()
    {
        // We reserved the /Pages object number early, so that the /Page
        // objects could refer to their parent. We finally have enough
        // information to go fill it in. Using lower level calls to manipulate
        // the offset record in two spots, because we are placing objects
        // out of order in the file.

        // PAGES
        const int kPagesObjectNumber = 2;
        offsets_[kPagesObjectNumber] = offsets_[offsets_.Count - 1]; // manipulation #1
        var pages = new StringBuilder();
        pages.Append(Num(kPagesObjectNumber)).Append(" 0 obj\n<<\n  /Type /Pages\n  /Kids [ ");
        foreach (int page in pages_)
        {
            pages.Append(Num(page)).Append(" 0 R ");
        }
        pages.Append("]\n  /Count ").Append(Num(pages_.Count)).Append("\n>>\nendobj\n");
        int pages_objsize = AppendLatin1(pages.ToString());
        offsets_[offsets_.Count - 1] += pages_objsize; // manipulation #2

        // INFO
        string utf16_title = "FEFF"; // byte_order_marker
        int[] unicodes = UNICHAR.UTF8ToUTF32(Title);
        foreach (int code in unicodes)
        {
            string? utf16 = CodepointToUtf16be(code);
            if (utf16 != null)
            {
                utf16_title += utf16;
            }
        }

        string datestr = Leptonica.Utils.GetFormattedDate();
        string info =
            Num(obj_) + " 0 obj\n" +
            "<<\n" +
            "  /Producer (Tesseract " + TessBaseApi.Version() + ")\n" +
            "  /CreationDate (D:" + datestr + ")\n" +
            "  /Title <" + utf16_title + ">\n" +
            ">>\n" +
            "endobj\n";
        AppendPDFObject(info);

        AppendLatin1("xref\n0 " + Num(obj_) + "\n0000000000 65535 f \n");
        for (int i = 1; i < obj_; i++)
        {
            AppendLatin1(offsets_[i].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }
        AppendLatin1(
            "trailer\n" +
            "<<\n" +
            "  /Size " + Num(obj_) + "\n" +
            "  /Root 1 0 R\n" + // catalog
            "  /Info " + Num(obj_ - 1) + " 0 R\n" + // info
            ">>\nstartxref\n" + Num(offsets_[offsets_.Count - 1]) + "\n%%EOF\n");
        return true;
    }

    // pdfrenderer.cpp: TessPDFRenderer (the zlibCompress of leptonica at its default level, 6). Compressed bytes differ
    // between implementations; the decompressed data is the same.
    private static byte[] ZlibCompress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }
}
