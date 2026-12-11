// Port of Tesseract 5.5.5 src/api/hocrrenderer.cpp: TessBaseAPI::GetHOCRText and TessHOcrRenderer.
//
// Not ported, and why:
// - hocr_images does not exist in the pinned upstream 5.5.5 LSTM build.
// - The TODO diagnostic for PT_NOISE is omitted; the upstream assertion is retained.
// - TessHOcrRenderer's FILE output is represented by TessResultRenderer's Stream and memory output.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using PolyBlockType = Tesseract.CCStruct.PolyBlockType;

namespace Tesseract;

/// <summary>hOCR escaping and numeric formatting shared by the API renderers (baseapi.cpp: HOcrEscape).</summary>
internal static class ApiRendererText
{
    // baseapi.cpp: HOcrEscape. Replaces the five characters escaped by upstream HOcrEscape.
    internal static string Escape(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (char value in text)
        {
            if (value == '\0')
            {
                break;
            }
            switch (value)
            {
                case '<':
                    result.Append("&lt;");
                    break;
                case '>':
                    result.Append("&gt;");
                    break;
                case '&':
                    result.Append("&amp;");
                    break;
                case '"':
                    result.Append("&quot;");
                    break;
                case '\'':
                    result.Append("&#39;");
                    break;
                default:
                    result.Append(value);
                    break;
            }
        }
        return result.ToString();
    }

    // hocrrenderer.cpp: numeric output from the classic-locale stringstream.
    internal static string G(float value, int precision = 6)
    {
        return GlibcPrintf.FormatG(value, precision);
    }

    // hocrrenderer.cpp: numeric output from the classic-locale stringstream.
    internal static string G(double value, int precision = 6)
    {
        return GlibcPrintf.FormatG(value, precision);
    }

    // altorenderer.cpp: fixed confidence output from the classic-locale stringstream.
    internal static string F(float value, int precision)
    {
        return GlibcPrintf.FormatF(value, precision);
    }

    // Renderer output uses the C++ locale-independent decimal integer representation.
    internal static string N(int value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    // pagerenderer.cpp: uint32_t polygon bounds use unsigned decimal output.
    internal static string U(uint value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>HTML-formatted hOCR text from the recognized page (hocrrenderer.cpp: TessBaseAPI::GetHOCRText).</summary>
public sealed partial class TessBaseApi
{
    /// <summary>Gets the hOCR text as UTF-8 bytes (hocrrenderer.cpp: TessBaseAPI::GetHOCRText).</summary>
    /// <param name="pageNumber">The zero-based page number; hOCR uses one-based IDs.</param>
    /// <returns>The hOCR fragment, or null if recognition fails.</returns>
    public byte[]? GetHOCRTextBytes(int pageNumber = 0)
    {
        return GetHOCRText(null, pageNumber);
    }

    /// <summary>Gets the hOCR text (hocrrenderer.cpp: TessBaseAPI::GetHOCRText).</summary>
    /// <param name="pageNumber">The zero-based page number; hOCR uses one-based IDs.</param>
    /// <returns>The hOCR fragment, or null if recognition fails.</returns>
    public string? GetHOCRText(int pageNumber = 0)
    {
        byte[]? text = GetHOCRTextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    // hocrrenderer.cpp: TessBaseAPI::GetHOCRText(ETEXT_DESC *, int).
    // ETEXT_DESC is internal to the current API surface, so this overload is internal as well.
    internal byte[]? GetHOCRText(ETEXT_DESC? monitor, int pageNumber)
    {
        if (tesseract_ == null || ((page_res_ == null || !recognition_done_) && Recognize(monitor) < 0))
        {
            return null;
        }

        int lineCount = 1;
        int blockCount = 1;
        int paragraphCount = 1;
        int wordCount = 1;
        int symbolCount = 1;
        int timestepCount = 1;
        int choiceCount = 1;
        int pageId = pageNumber + 1;
        bool paragraphIsLtr = true;
        string? paragraphLanguage = null;
        GetBoolVariable("hocr_font_info", out bool fontInfo);
        GetBoolVariable("hocr_char_boxes", out bool hocrBoxes);

        if (input_file_.Length == 0)
        {
            SetInputName(null);
        }

        var hocr = new StringBuilder();
        hocr.Append("  <div class='ocr_page'")
            .Append(" id='")
            .Append("page_").Append(ApiRendererText.N(pageId)).Append("'")
            .Append(" title='image \"");
        if (input_file_.Length != 0)
        {
            hocr.Append(ApiRendererText.Escape(input_file_));
        }
        else
        {
            hocr.Append("unknown");
        }
        int resolution = thresholder_ == null ? -1 : thresholder_.GetOutputYResolution();
        hocr.Append("\"; bbox ").Append(ApiRendererText.N(OutputLength(rect_left_))).Append(' ')
            .Append(ApiRendererText.N(OutputLength(rect_top_))).Append(' ')
            .Append(ApiRendererText.N(OutputLength(rect_width_))).Append(' ')
            .Append(ApiRendererText.N(OutputLength(rect_height_))).Append("; ppageno ")
            .Append(ApiRendererText.N(pageNumber)).Append("; scan_res ")
            .Append(ApiRendererText.N(resolution)).Append(' ')
            .Append(ApiRendererText.N(resolution)).Append("'>\n");

        ResultIterator? resultIterator = GetIterator();
        if (resultIterator == null)
        {
            return null;
        }
        while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK))
        {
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
                    resultIterator.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out left, out top, out right, out bottom);
                    hocr.Append("   <div class='ocr_photo' id='block_")
                        .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(blockCount++))
                        .Append("' title=\"bbox ").Append(ApiRendererText.N(left)).Append(' ')
                        .Append(ApiRendererText.N(top)).Append(' ').Append(ApiRendererText.N(right)).Append(' ')
                        .Append(ApiRendererText.N(bottom)).Append("\"></div>\n");
                    resultIterator.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                case PolyBlockType.PT_HORZ_LINE:
                case PolyBlockType.PT_VERT_LINE:
                    resultIterator.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out left, out top, out right, out bottom);
                    hocr.Append("   <div class='ocr_separator' id='block_")
                        .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(blockCount++))
                        .Append("' title=\"bbox ").Append(ApiRendererText.N(left)).Append(' ')
                        .Append(ApiRendererText.N(top)).Append(' ').Append(ApiRendererText.N(right)).Append(' ')
                        .Append(ApiRendererText.N(bottom)).Append("\"></div>\n");
                    resultIterator.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                case PolyBlockType.PT_NOISE:
                    PageIterator.AssertHost(false, "false");
                    break;
                default:
                    break;
            }

            if (resultIterator.Empty(PageIteratorLevel.RIL_WORD))
            {
                resultIterator.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }

            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_BLOCK))
            {
                paragraphIsLtr = true;
                hocr.Append("   <div class='ocr_carea' id='block_")
                    .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(blockCount)).Append('\'');
                AddBoxToHocr(resultIterator, PageIteratorLevel.RIL_BLOCK, hocr);
            }
            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
            {
                hocr.Append("\n    <p class='ocr_par'");
                paragraphIsLtr = resultIterator.ParagraphIsLtr();
                if (!paragraphIsLtr)
                {
                    hocr.Append(" dir='rtl'");
                }
                hocr.Append(" id='par_").Append(ApiRendererText.N(pageId)).Append('_')
                    .Append(ApiRendererText.N(paragraphCount)).Append('\'');
                paragraphLanguage = resultIterator.WordRecognitionLanguage();
                if (paragraphLanguage != null)
                {
                    hocr.Append(" lang='").Append(ApiRendererText.Escape(paragraphLanguage)).Append('\'');
                }
                AddBoxToHocr(resultIterator, PageIteratorLevel.RIL_PARA, hocr);
            }
            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                hocr.Append("\n     <span class='");
                switch (blockType)
                {
                    case PolyBlockType.PT_HEADING_TEXT:
                        hocr.Append("ocr_header");
                        break;
                    case PolyBlockType.PT_PULLOUT_TEXT:
                        hocr.Append("ocr_textfloat");
                        break;
                    case PolyBlockType.PT_CAPTION_TEXT:
                        hocr.Append("ocr_caption");
                        break;
                    case PolyBlockType.PT_FLOWING_IMAGE:
                    case PolyBlockType.PT_HEADING_IMAGE:
                    case PolyBlockType.PT_PULLOUT_IMAGE:
                        PageIterator.AssertHost(false, "false");
                        break;
                    default:
                        hocr.Append("ocr_line");
                        break;
                }
                hocr.Append("' id='line_").Append(ApiRendererText.N(pageId)).Append('_')
                    .Append(ApiRendererText.N(lineCount)).Append('\'');
                AddBoxToHocr(resultIterator, PageIteratorLevel.RIL_TEXTLINE, hocr);
            }

            int lstmChoiceMode = tesseract_.lstm_choice_mode.Value;
            List<List<List<(byte[] first, float second)>>>? rawTimestepMap = null;
            List<List<(byte[] first, float second)>>? ctcMap = null;
            if (lstmChoiceMode != 0)
            {
                ctcMap = resultIterator.GetBestLSTMSymbolChoices();
                rawTimestepMap = resultIterator.GetRawLSTMTimesteps();
            }
            hocr.Append("\n      <span class='ocrx_word' id='word_")
                .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('\'');
            resultIterator.BoundingBox(PageIteratorLevel.RIL_WORD, out left, out top, out right, out bottom);
            string? fontName = resultIterator.WordFontAttributes(out bool bold, out bool italic, out bool underlined,
                out _, out _, out _, out int pointSize, out _);
            hocr.Append(" title='bbox ").Append(ApiRendererText.N(left)).Append(' ')
                .Append(ApiRendererText.N(top)).Append(' ').Append(ApiRendererText.N(right)).Append(' ')
                .Append(ApiRendererText.N(bottom)).Append("; x_wconf ")
                .Append(ApiRendererText.N((int)resultIterator.Confidence(PageIteratorLevel.RIL_WORD)));
            if (fontInfo)
            {
                if (fontName != null)
                {
                    hocr.Append("; x_font ").Append(ApiRendererText.Escape(fontName));
                }
                hocr.Append("; x_fsize ").Append(ApiRendererText.N(pointSize));
            }
            hocr.Append('\'');
            string? language = resultIterator.WordRecognitionLanguage();
            if (language != null && (paragraphLanguage == null || !string.Equals(language, paragraphLanguage, StringComparison.Ordinal)))
            {
                hocr.Append(" lang='").Append(ApiRendererText.Escape(language)).Append('\'');
            }
            switch (resultIterator.WordDirection())
            {
                case StrongScriptDirection.DIR_LEFT_TO_RIGHT:
                    if (!paragraphIsLtr)
                    {
                        hocr.Append(" dir='ltr'");
                    }
                    break;
                case StrongScriptDirection.DIR_RIGHT_TO_LEFT:
                    if (paragraphIsLtr)
                    {
                        hocr.Append(" dir='rtl'");
                    }
                    break;
                case StrongScriptDirection.DIR_MIX:
                case StrongScriptDirection.DIR_NEUTRAL:
                default:
                    break;
            }
            hocr.Append('>');
            bool lastWordInLine = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_WORD);
            bool lastWordInParagraph = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_PARA, PageIteratorLevel.RIL_WORD);
            bool lastWordInBlock = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_WORD);
            if (bold)
            {
                hocr.Append("<strong>");
            }
            if (italic)
            {
                hocr.Append("<em>");
            }
            if (underlined)
            {
                hocr.Append("<u>");
            }
            do
            {
                byte[]? graphemeBytes = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (graphemeBytes != null && graphemeBytes.Length != 0 && graphemeBytes[0] != 0)
                {
                    string grapheme = Encoding.UTF8.GetString(graphemeBytes);
                    if (hocrBoxes)
                    {
                        resultIterator.BoundingBox(PageIteratorLevel.RIL_SYMBOL, out left, out top, out right, out bottom);
                        hocr.Append("\n       <span class='ocrx_cinfo' title='x_bboxes ")
                            .Append(ApiRendererText.N(left)).Append(' ').Append(ApiRendererText.N(top)).Append(' ')
                            .Append(ApiRendererText.N(right)).Append(' ').Append(ApiRendererText.N(bottom))
                            .Append("; x_conf ").Append(ApiRendererText.G(resultIterator.Confidence(PageIteratorLevel.RIL_SYMBOL), 8))
                            .Append("'>");
                    }
                    hocr.Append(ApiRendererText.Escape(grapheme));
                    if (hocrBoxes)
                    {
                        hocr.Append("</span>");
                        var choiceIterator = new ChoiceIterator(resultIterator);
                        if (lstmChoiceMode == 1 && choiceIterator.Timesteps() is List<List<(byte[] first, float second)>> symbol)
                        {
                            hocr.Append("\n        <span class='ocr_symbol' id='symbol_")
                                .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                .Append(ApiRendererText.N(symbolCount)).Append("'>");
                            foreach (List<(byte[] first, float second)> timestep in symbol)
                            {
                                hocr.Append("\n         <span class='ocrx_cinfo' id='timestep")
                                    .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                    .Append(ApiRendererText.N(timestepCount)).Append("'>");
                                foreach ((byte[] first, float second) choice in timestep)
                                {
                                    hocr.Append("\n          <span class='ocrx_cinfo' id='choice_")
                                        .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                        .Append(ApiRendererText.N(choiceCount)).Append("' title='x_confs ")
                                        .Append(ApiRendererText.N((int)(choice.second * 100.0f))).Append("'>")
                                        .Append(ApiRendererText.Escape(Encoding.UTF8.GetString(choice.first)))
                                        .Append("</span>");
                                    ++choiceCount;
                                }
                                hocr.Append("</span>");
                                ++timestepCount;
                            }
                            hocr.Append("\n        </span>");
                            ++symbolCount;
                        }
                        else if (lstmChoiceMode == 2)
                        {
                            hocr.Append("\n        <span class='ocrx_cinfo' id='lstm_choices_")
                                .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                .Append(ApiRendererText.N(timestepCount)).Append("'>");
                            do
                            {
                                byte[]? choice = choiceIterator.GetUTF8Text();
                                float choiceConfidence = choiceIterator.Confidence();
                                if (choice != null)
                                {
                                    hocr.Append("\n         <span class='ocrx_cinfo' id='choice_")
                                        .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                        .Append(ApiRendererText.N(choiceCount)).Append("' title='x_confs ")
                                        .Append(ApiRendererText.G(choiceConfidence, 8)).Append("'>")
                                        .Append(ApiRendererText.Escape(Encoding.UTF8.GetString(choice))).Append("</span>");
                                    ++choiceCount;
                                }
                            } while (choiceIterator.Next());
                            hocr.Append("\n        </span>");
                            ++timestepCount;
                        }
                    }
                }
                resultIterator.Next(PageIteratorLevel.RIL_SYMBOL);
            } while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK) &&
                     !resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));
            if (underlined)
            {
                hocr.Append("</u>");
            }
            if (italic)
            {
                hocr.Append("</em>");
            }
            if (bold)
            {
                hocr.Append("</strong>");
            }
            if (lstmChoiceMode == 1 && !hocrBoxes && rawTimestepMap != null)
            {
                foreach (List<List<(byte[] first, float second)>> symbol in rawTimestepMap)
                {
                    hocr.Append("\n       <span class='ocr_symbol' id='symbol_")
                        .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                        .Append(ApiRendererText.N(symbolCount)).Append("'>");
                    foreach (List<(byte[] first, float second)> timestep in symbol)
                    {
                        hocr.Append("\n        <span class='ocrx_cinfo' id='timestep")
                            .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                            .Append(ApiRendererText.N(timestepCount)).Append("'>");
                        foreach ((byte[] first, float second) choice in timestep)
                        {
                            hocr.Append("\n         <span class='ocrx_cinfo' id='choice_")
                                .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                .Append(ApiRendererText.N(choiceCount)).Append("' title='x_confs ")
                                .Append(ApiRendererText.N((int)(choice.second * 100.0f))).Append("'>")
                                .Append(ApiRendererText.Escape(Encoding.UTF8.GetString(choice.first))).Append("</span>");
                            ++choiceCount;
                        }
                        hocr.Append("</span>");
                        ++timestepCount;
                    }
                    hocr.Append("</span>");
                    ++symbolCount;
                }
            }
            else if (lstmChoiceMode == 2 && !hocrBoxes && ctcMap != null)
            {
                foreach (List<(byte[] first, float second)> timestep in ctcMap)
                {
                    if (timestep.Count > 0)
                    {
                        hocr.Append("\n       <span class='ocrx_cinfo' id='lstm_choices_")
                            .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                            .Append(ApiRendererText.N(timestepCount)).Append("'>");
                        foreach ((byte[] first, float second) choice in timestep)
                        {
                            float confidence = (float)(100.0 - tesseract_.lstm_rating_coefficient.Value * choice.second);
                            if (confidence < 0.0f)
                            {
                                confidence = 0.0f;
                            }
                            if (confidence > 100.0f)
                            {
                                confidence = 100.0f;
                            }
                            hocr.Append("\n        <span class='ocrx_cinfo' id='choice_")
                                .Append(ApiRendererText.N(pageId)).Append('_').Append(ApiRendererText.N(wordCount)).Append('_')
                                .Append(ApiRendererText.N(choiceCount)).Append("' title='x_confs ")
                                .Append(ApiRendererText.G(confidence, 8)).Append("'>")
                                .Append(ApiRendererText.Escape(Encoding.UTF8.GetString(choice.first))).Append("</span>");
                            ++choiceCount;
                        }
                        hocr.Append("</span>");
                        ++timestepCount;
                    }
                }
            }
            if (hocrBoxes || lstmChoiceMode > 0)
            {
                hocr.Append("\n      ");
            }
            hocr.Append("</span>");
            timestepCount = 1;
            choiceCount = 1;
            ++wordCount;
            if (lastWordInLine)
            {
                hocr.Append("\n     </span>");
                ++lineCount;
            }
            if (lastWordInParagraph)
            {
                hocr.Append("\n    </p>\n");
                ++paragraphCount;
                paragraphIsLtr = true;
            }
            if (lastWordInBlock)
            {
                hocr.Append("   </div>\n");
                ++blockCount;
            }
        }
        hocr.Append("  </div>\n");
        return Encoding.UTF8.GetBytes(hocr.ToString());
    }

    // hocrrenderer.cpp: AddBoxTohOCR. Appends the bounding box and line metrics at the selected level.
    private static void AddBoxToHocr(ResultIterator iterator, PageIteratorLevel level, StringBuilder hocr)
    {
        iterator.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        hocr.Append(" title=\"bbox ").Append(ApiRendererText.N(left)).Append(' ')
            .Append(ApiRendererText.N(top)).Append(' ').Append(ApiRendererText.N(right)).Append(' ')
            .Append(ApiRendererText.N(bottom));
        if (level == PageIteratorLevel.RIL_TEXTLINE)
        {
            AddBaselineCoordsToHocr(iterator, level, hocr);
            iterator.RowAttributes(out float rowHeight, out float descenders, out float ascenders);
            hocr.Append("; x_size ").Append(ApiRendererText.G(rowHeight, 8))
                .Append("; x_descenders ").Append(ApiRendererText.G(-descenders, 8))
                .Append("; x_ascenders ").Append(ApiRendererText.G(ascenders, 8));
        }
        hocr.Append("\">");
    }

    // hocrrenderer.cpp: round. C++ round rounds halfway cases away from zero.
    private static double RoundAwayFromZero(double value)
    {
        return value >= 0.0 ? Math.Floor(value + 0.5) : Math.Ceiling(value - 0.5);
    }

    // hocrrenderer.cpp: AddBaselineCoordsTohOCR. Appends the hOCR baseline or textangle properties.
    private static void AddBaselineCoordsToHocr(ResultIterator iterator, PageIteratorLevel level, StringBuilder hocr)
    {
        iterator.Orientation(out Orientation orientation, out _, out _, out _);
        if (orientation != Orientation.ORIENTATION_PAGE_UP)
        {
            hocr.Append("; textangle ").Append(ApiRendererText.N(360 - (int)orientation * 90));
            return;
        }
        iterator.BoundingBox(level, out int left, out _, out _, out int bottom);
        if (!iterator.Baseline(level, out int x1, out int y1, out int x2, out int y2))
        {
            return;
        }
        x1 -= left;
        x2 -= left;
        y1 -= bottom;
        y2 -= bottom;
        if (x1 == x2)
        {
            return;
        }
        double p1 = (y2 - y1) / (double)(x2 - x1);
        double p0 = y1 - p1 * x1;
        double roundedP1 = RoundAwayFromZero(p1 * 1000.0) / 1000.0;
        double roundedP0 = RoundAwayFromZero(p0 * 1000.0) / 1000.0;
        hocr.Append("; baseline ").Append(ApiRendererText.G(roundedP1, 8)).Append(' ')
            .Append(ApiRendererText.G(roundedP0, 8));
    }
}

/// <summary>Renders recognized results as hOCR (hocrrenderer.cpp: TessHOcrRenderer).</summary>
public sealed class TessHOcrRenderer : TessResultRenderer
{
    private readonly bool font_info_;

    /// <summary>Writes to outputbase + ".hocr", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The output file name without the extension.</param>
    /// <param name="fontInfo">Whether font attributes are included in the hOCR capabilities header.</param>
    public TessHOcrRenderer(string outputbase, bool fontInfo = false)
        : base(outputbase, "hocr")
    {
        font_info_ = fontInfo;
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="leaveOpen">If true, disposal leaves the stream open.</param>
    /// <param name="fontInfo">Whether font attributes are included in the hOCR capabilities header.</param>
    public TessHOcrRenderer(Stream output, bool leaveOpen = false, bool fontInfo = false)
        : base(output, "hocr", leaveOpen)
    {
        font_info_ = fontInfo;
    }

    /// <summary>Writes to an in-memory buffer returned by GetOutputBytes.</summary>
    public TessHOcrRenderer()
        : base("hocr")
    {
        font_info_ = false;
    }

    /// <summary>Writes to memory and includes font capabilities when <paramref name="fontInfo"/> is true.</summary>
    /// <param name="fontInfo">Whether font attributes are included in the hOCR capabilities header.</param>
    public TessHOcrRenderer(bool fontInfo)
        : base("hocr")
    {
        font_info_ = fontInfo;
    }

    // hocrrenderer.cpp: TessHOcrRenderer::BeginDocumentHandler.
    /// <inheritdoc />
    protected override bool BeginDocumentHandler()
    {
        AppendString(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\"\n" +
            "    \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">\n" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" xml:lang=\"en\" lang=\"en\">\n" +
            " <head>\n  <title>");
        AppendString(ApiRendererText.Escape(Title));
        AppendString(
            "</title>\n" +
            "  <meta http-equiv=\"Content-Type\" content=\"text/html;charset=utf-8\"/>\n" +
            "  <meta name='ocr-system' content='tesseract " + TessBaseApi.Version() + "' />\n" +
            "  <meta name='ocr-capabilities' content='ocr_page ocr_carea ocr_par ocr_line ocrx_word ocrp_dir ocrp_lang ocrp_wconf");
        if (font_info_)
        {
            AppendString(" ocrp_font ocrp_fsize");
        }
        AppendString("'/>\n </head>\n <body>\n");
        return true;
    }

    // hocrrenderer.cpp: TessHOcrRenderer::EndDocumentHandler.
    /// <inheritdoc />
    protected override bool EndDocumentHandler()
    {
        AppendString(" </body>\n</html>\n");
        return true;
    }

    // hocrrenderer.cpp: TessHOcrRenderer::AddImageHandler.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        byte[]? hocr = api.GetHOCRTextBytes(ImageNum);
        if (hocr == null)
        {
            return false;
        }
        AppendData(hocr, hocr.Length);
        return true;
    }
}
