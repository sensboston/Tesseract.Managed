// Port of Tesseract 5.5.5 src/api/altorenderer.cpp: TessBaseAPI::GetAltoText and TessAltoRenderer.
//
// Not ported, and why:
// - The TODO diagnostic for PT_NOISE is omitted; the upstream assertion is retained.
// - TessAltoRenderer's FILE output is represented by TessResultRenderer's Stream and memory output.

using System;
using System.IO;
using System.Text;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using PolyBlockType = Tesseract.CCStruct.PolyBlockType;

namespace Tesseract;

/// <summary>ALTO XML text from the recognized page (altorenderer.cpp: TessBaseAPI::GetAltoText).</summary>
public sealed partial class TessBaseApi
{
    /// <summary>Gets ALTO XML as UTF-8 bytes (altorenderer.cpp: TessBaseAPI::GetAltoText).</summary>
    /// <param name="pageNumber">The zero-based page number.</param>
    /// <returns>The ALTO page fragment, or null if recognition fails.</returns>
    public byte[]? GetAltoTextBytes(int pageNumber = 0)
    {
        return GetAltoText(null, pageNumber);
    }

    /// <summary>Gets ALTO XML text (altorenderer.cpp: TessBaseAPI::GetAltoText).</summary>
    /// <param name="pageNumber">The zero-based page number.</param>
    /// <returns>The ALTO page fragment, or null if recognition fails.</returns>
    public string? GetAltoText(int pageNumber = 0)
    {
        byte[]? text = GetAltoTextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    // altorenderer.cpp: TessBaseAPI::GetAltoText(ETEXT_DESC *, int).
    // ETEXT_DESC is internal to the current API surface, so this overload is internal as well.
    internal byte[]? GetAltoText(ETEXT_DESC? monitor, int pageNumber)
    {
        if (tesseract_ == null || ((page_res_ == null || !recognition_done_) && Recognize(monitor) < 0))
        {
            return null;
        }
        if (input_file_.Length == 0)
        {
            SetInputName(null);
        }

        var alto = new StringBuilder();
        alto.Append("\t\t<Page WIDTH=\"").Append(ApiRendererText.N(OutputLength(rect_width_)))
            .Append("\" HEIGHT=\"").Append(ApiRendererText.N(OutputLength(rect_height_)))
            .Append("\" PHYSICAL_IMG_NR=\"").Append(ApiRendererText.N(pageNumber))
            .Append("\" ID=\"page_").Append(ApiRendererText.N(pageNumber)).Append("\">\n")
            .Append("\t\t\t<PrintSpace HPOS=\"0\" VPOS=\"0\"")
            .Append(" WIDTH=\"").Append(ApiRendererText.N(OutputLength(rect_width_)))
            .Append("\" HEIGHT=\"").Append(ApiRendererText.N(OutputLength(rect_height_))).Append("\">\n");

        ResultIterator? resultIterator = GetIterator();
        if (resultIterator == null)
        {
            return null;
        }
        int lineCount = 0;
        int textBlockCount = 0;
        int composedBlockCount = 0;
        int wordCount = 0;
        while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (resultIterator.Empty(PageIteratorLevel.RIL_WORD))
            {
                resultIterator.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }

            int left;
            int top;
            int right;
            int bottom;
            PolyBlockType blockType = resultIterator.BlockType();
            switch (blockType)
            {
                case PolyBlockType.PT_FLOWING_IMAGE:
                case PolyBlockType.PT_HEADING_IMAGE:
                case PolyBlockType.PT_PULLOUT_IMAGE:
                    alto.Append("\t\t\t\t<Illustration ID=\"")
                        .Append(GetId("cblock", pageNumber, composedBlockCount++)).Append('"');
                    AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_BLOCK, alto);
                    alto.Append("</Illustration>\n");
                    resultIterator.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                case PolyBlockType.PT_HORZ_LINE:
                case PolyBlockType.PT_VERT_LINE:
                    alto.Append("\t\t\t\t<GraphicalElement ID=\"")
                        .Append(GetId("cblock", pageNumber, composedBlockCount++)).Append('"');
                    AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_BLOCK, alto);
                    alto.Append("</GraphicalElement >\n");
                    resultIterator.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                case PolyBlockType.PT_NOISE:
                    PageIterator.AssertHost(false, "false");
                    break;
                default:
                    break;
            }

            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_BLOCK))
            {
                alto.Append("\t\t\t\t<ComposedBlock ID=\"")
                    .Append(GetId("cblock", pageNumber, composedBlockCount)).Append('"');
                AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_BLOCK, alto);
                alto.Append('\n');
            }
            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
            {
                alto.Append("\t\t\t\t\t<TextBlock ID=\"")
                    .Append(GetId("block", pageNumber, textBlockCount)).Append('"');
                AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_PARA, alto);
                alto.Append('\n');
            }
            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                alto.Append("\t\t\t\t\t\t<TextLine ID=\"")
                    .Append(GetId("line", pageNumber, lineCount)).Append('"');
                AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_TEXTLINE, alto);
                alto.Append('\n');
            }

            alto.Append("\t\t\t\t\t\t\t<String ID=\"")
                .Append(GetId("string", pageNumber, wordCount)).Append('"');
            AddBoxToAlto(resultIterator, PageIteratorLevel.RIL_WORD, alto);
            string wordStyle = GetWordStyle(resultIterator);
            alto.Append(" CONTENT=\"");

            bool lastWordInLine = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_WORD);
            bool lastWordInTextBlock = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_PARA, PageIteratorLevel.RIL_WORD);
            bool lastWordInComposedBlock = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_WORD);
            resultIterator.BoundingBox(PageIteratorLevel.RIL_WORD, out left, out top, out right, out bottom);
            do
            {
                byte[]? grapheme = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (grapheme != null && grapheme.Length != 0 && grapheme[0] != 0)
                {
                    alto.Append(ApiRendererText.Escape(Encoding.UTF8.GetString(grapheme)));
                }
                resultIterator.Next(PageIteratorLevel.RIL_SYMBOL);
            } while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK) &&
                     !resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));

            alto.Append('"');
            if (wordStyle.Length != 0)
            {
                alto.Append(" STYLE=\"").Append(wordStyle).Append('"');
            }
            alto.Append("/>");
            ++wordCount;

            if (lastWordInLine)
            {
                alto.Append("\n\t\t\t\t\t\t</TextLine>\n");
                ++lineCount;
            }
            else
            {
                int horizontalPosition = right;
                int verticalPosition = top;
                resultIterator.BoundingBox(PageIteratorLevel.RIL_WORD, out left, out top, out right, out bottom);
                int width = left - horizontalPosition;
                alto.Append("<SP WIDTH=\"").Append(ApiRendererText.N(width))
                    .Append("\" VPOS=\"").Append(ApiRendererText.N(verticalPosition))
                    .Append("\" HPOS=\"").Append(ApiRendererText.N(horizontalPosition)).Append("\"/>\n");
            }
            if (lastWordInTextBlock)
            {
                alto.Append("\t\t\t\t\t</TextBlock>\n");
                ++textBlockCount;
            }
            if (lastWordInComposedBlock)
            {
                alto.Append("\t\t\t\t</ComposedBlock>\n");
                ++composedBlockCount;
            }
        }

        alto.Append("\t\t\t</PrintSpace>\n")
            .Append("\t\t</Page>\n");
        return Encoding.UTF8.GetBytes(alto.ToString());
    }

    // altorenderer.cpp: AddBoxToAlto. Adds coordinates and the word confidence where applicable.
    private static void AddBoxToAlto(ResultIterator iterator, PageIteratorLevel level, StringBuilder alto)
    {
        iterator.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        alto.Append(" HPOS=\"").Append(ApiRendererText.N(left)).Append('"')
            .Append(" VPOS=\"").Append(ApiRendererText.N(top)).Append('"')
            .Append(" WIDTH=\"").Append(ApiRendererText.N(right - left)).Append('"')
            .Append(" HEIGHT=\"").Append(ApiRendererText.N(bottom - top)).Append('"');
        if (level == PageIteratorLevel.RIL_WORD)
        {
            int wordConfidence = (int)iterator.Confidence(PageIteratorLevel.RIL_WORD);
            alto.Append(" WC=\"").Append(ApiRendererText.F(wordConfidence / 100.0f, 2)).Append('"');
        }
        else
        {
            alto.Append('>');
        }
    }

    // altorenderer.cpp: GetID. Adds the page number to ids only after the first page.
    private static string GetId(string prefix, int pageNumber, int counter)
    {
        if (pageNumber == 0)
        {
            return prefix + "_" + ApiRendererText.N(counter);
        }
        return prefix + "_" + ApiRendererText.N(pageNumber) + "_" + ApiRendererText.N(counter);
    }

    // altorenderer.cpp: GetWordStyle. Returns the supported PAGE font attributes in ALTO order.
    private static string GetWordStyle(ResultIterator iterator)
    {
        iterator.WordFontAttributes(out bool bold, out bool italic, out bool underlined, out _, out _, out bool smallCaps,
            out _, out _);
        var style = new StringBuilder();
        if (bold)
        {
            style.Append("bold ");
        }
        if (italic)
        {
            style.Append("italics ");
        }
        if (smallCaps)
        {
            style.Append("smallcaps ");
        }
        if (underlined)
        {
            style.Append("underline ");
        }
        if (style.Length != 0)
        {
            style.Length--;
        }
        return style.ToString();
    }
}

/// <summary>Renders recognized results as ALTO XML (altorenderer.cpp: TessAltoRenderer).</summary>
public sealed class TessAltoRenderer : TessResultRenderer
{
    private bool begin_document_;

    /// <summary>Writes to outputbase + ".xml", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The output file name without the extension.</param>
    public TessAltoRenderer(string outputbase)
        : base(outputbase, "xml")
    {
        begin_document_ = false;
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="leaveOpen">If true, disposal leaves the stream open.</param>
    public TessAltoRenderer(Stream output, bool leaveOpen = false)
        : base(output, "xml", leaveOpen)
    {
        begin_document_ = false;
    }

    /// <summary>Writes to an in-memory buffer returned by GetOutputBytes.</summary>
    public TessAltoRenderer()
        : base("xml")
    {
        begin_document_ = false;
    }

    // altorenderer.cpp: TessAltoRenderer::BeginDocumentHandler.
    /// <inheritdoc />
    protected override bool BeginDocumentHandler()
    {
        begin_document_ = true;
        return true;
    }

    // altorenderer.cpp: TessAltoRenderer::AddImageHandler.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        if (begin_document_)
        {
            AppendString(
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<alto xmlns=\"http://www.loc.gov/standards/alto/ns-v3#\" " +
                "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
                "xsi:schemaLocation=\"http://www.loc.gov/standards/alto/ns-v3# " +
                "http://www.loc.gov/alto/v3/alto-3-0.xsd\">\n" +
                "\t<Description>\n" +
                "\t\t<MeasurementUnit>pixel</MeasurementUnit>\n" +
                "\t\t<sourceImageInformation>\n" +
                "\t\t\t<fileName>");
            if (api.InputName.Length != 0)
            {
                AppendString(ApiRendererText.Escape(api.InputName));
            }
            AppendString(
                "</fileName>\n" +
                "\t\t</sourceImageInformation>\n" +
                "\t\t<OCRProcessing ID=\"OCR_0\">\n" +
                "\t\t\t<ocrProcessingStep>\n" +
                "\t\t\t\t<processingSoftware>\n" +
                "\t\t\t\t\t<softwareName>Tesseract</softwareName>\n" +
                "\t\t\t\t\t<softwareVersion>");
            AppendString(TessBaseApi.Version());
            AppendString(
                "</softwareVersion>\n" +
                "\t\t\t\t</processingSoftware>\n" +
                "\t\t\t</ocrProcessingStep>\n" +
                "\t\t</OCRProcessing>\n" +
                "\t</Description>\n" +
                "\t<Layout>\n");
            begin_document_ = false;
        }

        byte[]? text = api.GetAltoTextBytes(ImageNum);
        if (text == null)
        {
            return false;
        }
        AppendData(text, text.Length);
        return true;
    }

    // altorenderer.cpp: TessAltoRenderer::EndDocumentHandler.
    /// <inheritdoc />
    protected override bool EndDocumentHandler()
    {
        AppendString("\t</Layout>\n</alto>\n");
        return true;
    }
}
