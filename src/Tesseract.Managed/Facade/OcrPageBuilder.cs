// The .NET facade (layer 2, M5.6 step B): makes an OcrPage from a recognized TessBaseApi, or from the layout analysis
// alone. No counterpart in upstream.
// It uses the public layer 1 API only (ResultIterator, ChoiceIterator, the getters and the renderers); there is no OCR
// logic here. The walk over the iterator follows the loop of the hOCR renderer (hocrrenderer.cpp).
using System;
using System.Collections.Generic;
using System.Text;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;

namespace Tesseract;

internal static class OcrPageBuilder
{
    // The page after a successful Recognize. pageNumber is the index of the page in a document (0 for one image).
    internal static OcrPage Build(TessBaseApi api, OcrOptions options, int pageNumber)
    {
        string text = api.GetUTF8Text() ?? string.Empty;
        float meanConfidence = api.MeanTextConf();
        Pix? input = api.GetInputImage();
        int width = input == null ? 0 : input.Width;
        int height = input == null ? 0 : input.Height;
        OcrOutputs outputs = options.Outputs;
        string? hocr = (outputs & OcrOutputs.Hocr) != 0 ? api.GetHOCRText(pageNumber) : null;
        string? tsv = (outputs & OcrOutputs.Tsv) != 0 ? api.GetTSVText(pageNumber) : null;
        string? alto = (outputs & OcrOutputs.Alto) != 0 ? api.GetAltoText(pageNumber) : null;
        string? pageXml = (outputs & OcrOutputs.Page) != 0 ? api.GetPAGEText(pageNumber) : null;
        byte[]? pdf = (outputs & OcrOutputs.Pdf) != 0 ? BuildPdf(api) : null;
        // The tree comes after the outputs: a ChoiceIterator removes the spaces from the choices of the word (as upstream does),
        // which the hOCR renderer would then show, so the outputs are made from the results as Recognize left them.
        IReadOnlyList<OcrBlock> blocks = BuildBlocks(api.GetIterator(), false, options.SymbolChoices);
        return new OcrPage(text, meanConfidence, blocks, width, height, api.GetSourceYResolution())
        {
            Hocr = hocr,
            Tsv = tsv,
            Alto = alto,
            PageXml = pageXml,
            Pdf = pdf,
        };
    }

    // The page after a successful layout analysis (TessBaseApi.AnalyseLayout): the blocks, paragraphs and lines of the
    // same walk as Build, without words, text, confidences or outputs. layout is null for a page without blocks.
    internal static OcrPage BuildLayout(TessBaseApi api, PageIterator? layout)
    {
        Pix? input = api.GetInputImage();
        int width = input == null ? 0 : input.Width;
        int height = input == null ? 0 : input.Height;
        IReadOnlyList<OcrBlock> blocks = BuildBlocks(layout, true, false);
        return new OcrPage(string.Empty, 0f, blocks, width, height, api.GetSourceYResolution());
    }

    // A searchable PDF of the image that the engine has, made by the layer 1 renderer.
    private static byte[] BuildPdf(TessBaseApi api)
    {
        using var renderer = new TessPDFRenderer(api.GetDatapath(), false);
        if (!renderer.BeginDocument(api.GetStringVariable("document_title") ?? string.Empty) ||
            !renderer.AddImage(api) || !renderer.EndDocument())
        {
            throw new OcrException("The PDF could not be made.");
        }
        return renderer.GetOutputBytes() ?? Array.Empty<byte>();
    }

    private static string Utf8(byte[]? bytes)
    {
        return bytes == null ? string.Empty : Encoding.UTF8.GetString(bytes);
    }

    private static OcrRect Box(PageIterator it, PageIteratorLevel level)
    {
        it.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        return new OcrRect(left, top, right - left, bottom - top);
    }

    private sealed class LineState
    {
        internal string Text = string.Empty;
        internal OcrRect Bounds;
        internal OcrBaseline Baseline;
        internal float Confidence;
        internal readonly List<OcrWord> Words = new List<OcrWord>();

        // The line has a word; in the layout alone the words are counted but not read.
        internal bool HasWords;
    }

    private sealed class ParagraphState
    {
        internal OcrRect Bounds;
        internal ParagraphJustification Justification;
        internal bool IsListItem;
        internal readonly List<OcrLine> Lines = new List<OcrLine>();
    }

    private sealed class BlockState
    {
        internal PolyBlockType Type;
        internal OcrRect Bounds;
        internal IReadOnlyList<OcrPoint>? Polygon;
        internal Orientation Orientation;
        internal WritingDirection Direction;
        internal TextlineOrder LineOrder;
        internal float Deskew;
        internal readonly List<OcrParagraph> Paragraphs = new List<OcrParagraph>();
    }

    // The tree of the page, from an iterator that starts at the first block: the ResultIterator of a recognition, or with
    // layoutOnly the PageIterator of the layout analysis, whose lines get no words (the same lines and blocks are kept: a
    // line without words is dropped and a text block without words is skipped in both cases).
    private static IReadOnlyList<OcrBlock> BuildBlocks(PageIterator? it, bool layoutOnly, bool symbolChoices)
    {
        var blocks = new List<OcrBlock>();
        if (it == null)
        {
            return blocks;
        }
        BlockState? block = null;
        ParagraphState? paragraph = null;
        LineState? line = null;
        while (!it.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            PolyBlockType type = it.BlockType();
            if (IsNotText(type))
            {
                // Images and separator lines have no words; the hOCR renderer takes the box at the line level.
                CloseBlock(blocks, ref block, ref paragraph, ref line);
                BlockState other = StartBlock(it, type, PageIteratorLevel.RIL_TEXTLINE);
                blocks.Add(FinishBlock(other));
                it.Next(PageIteratorLevel.RIL_BLOCK);
                continue;
            }
            if (it.Empty(PageIteratorLevel.RIL_WORD))
            {
                it.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }
            if (it.IsAtBeginningOf(PageIteratorLevel.RIL_BLOCK))
            {
                CloseBlock(blocks, ref block, ref paragraph, ref line);
                block = StartBlock(it, type, PageIteratorLevel.RIL_BLOCK);
            }
            if (it.IsAtBeginningOf(PageIteratorLevel.RIL_PARA))
            {
                CloseParagraph(block, ref paragraph, ref line);
                paragraph = StartParagraph(it);
            }
            if (it.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                CloseLine(paragraph, ref line);
                line = layoutOnly ? StartLayoutLine(it) : StartLine((ResultIterator)it);
            }
            bool lastWordInLine = it.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_WORD);
            bool lastWordInParagraph = it.IsAtFinalElement(PageIteratorLevel.RIL_PARA, PageIteratorLevel.RIL_WORD);
            bool lastWordInBlock = it.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_WORD);
            if (layoutOnly)
            {
                it.Next(PageIteratorLevel.RIL_WORD);
            }
            else
            {
                line?.Words.Add(ReadWord((ResultIterator)it, symbolChoices));
            }
            if (line != null)
            {
                line.HasWords = true;
            }
            if (lastWordInLine)
            {
                CloseLine(paragraph, ref line);
            }
            if (lastWordInParagraph)
            {
                CloseParagraph(block, ref paragraph, ref line);
            }
            if (lastWordInBlock)
            {
                CloseBlock(blocks, ref block, ref paragraph, ref line);
            }
        }
        CloseBlock(blocks, ref block, ref paragraph, ref line);
        return blocks;
    }

    // The block types that the hOCR renderer writes without words: images, separator lines and noise.
    private static bool IsNotText(PolyBlockType type)
    {
        switch (type)
        {
            case PolyBlockType.PT_FLOWING_IMAGE:
            case PolyBlockType.PT_HEADING_IMAGE:
            case PolyBlockType.PT_PULLOUT_IMAGE:
            case PolyBlockType.PT_HORZ_LINE:
            case PolyBlockType.PT_VERT_LINE:
            case PolyBlockType.PT_NOISE:
                return true;
            default:
                return false;
        }
    }

    private static BlockState StartBlock(PageIterator it, PolyBlockType type, PageIteratorLevel boxLevel)
    {
        var state = new BlockState { Type = type, Bounds = Box(it, boxLevel) };
        Pta? polygon = it.BlockPolygon();
        if (polygon != null)
        {
            var points = new List<OcrPoint>(polygon.Count);
            for (int i = 0; i < polygon.Count; i++)
            {
                polygon.GetIPt(i, out int x, out int y);
                points.Add(new OcrPoint(x, y));
            }
            state.Polygon = points.AsReadOnly();
        }
        it.Orientation(out Orientation orientation, out WritingDirection direction, out TextlineOrder order,
                       out float deskew);
        state.Orientation = orientation;
        state.Direction = direction;
        state.LineOrder = order;
        state.Deskew = deskew;
        return state;
    }

    private static ParagraphState StartParagraph(PageIterator it)
    {
        it.ParagraphInfo(out ParagraphJustification justification, out bool isListItem, out _, out _);
        return new ParagraphState
        {
            Bounds = Box(it, PageIteratorLevel.RIL_PARA),
            Justification = justification,
            IsListItem = isListItem,
        };
    }

    private static LineState StartLine(ResultIterator it)
    {
        string text = Utf8(it.GetUTF8Text(PageIteratorLevel.RIL_TEXTLINE));
        LineState line = StartLayoutLine(it);
        // The text of a line ends with the line break, and with a second one at the end of a paragraph.
        line.Text = text.TrimEnd('\n');
        line.Confidence = it.Confidence(PageIteratorLevel.RIL_TEXTLINE);
        return line;
    }

    // A line with its box and baseline only: no text, confidence 0.
    private static LineState StartLayoutLine(PageIterator it)
    {
        OcrBaseline baseline = default;
        if (it.Baseline(PageIteratorLevel.RIL_TEXTLINE, out int x1, out int y1, out int x2, out int y2))
        {
            baseline = new OcrBaseline(new OcrPoint(x1, y1), new OcrPoint(x2, y2));
        }
        return new LineState { Bounds = Box(it, PageIteratorLevel.RIL_TEXTLINE), Baseline = baseline };
    }

    // The word at the iterator; the iterator moves to the first symbol of the next word.
    private static OcrWord ReadWord(ResultIterator it, bool symbolChoices)
    {
        string wordText = Utf8(it.GetUTF8Text(PageIteratorLevel.RIL_WORD));
        OcrRect bounds = Box(it, PageIteratorLevel.RIL_WORD);
        float confidence = it.Confidence(PageIteratorLevel.RIL_WORD);
        string? language = it.WordRecognitionLanguage();
        bool fromDictionary = it.WordIsFromDictionary();
        bool numeric = it.WordIsNumeric();
        string? fontName = it.WordFontAttributes(out bool bold, out bool italic, out bool underlined,
                                                 out bool monospace, out bool serif, out bool smallCaps,
                                                 out int pointSize, out int fontId);
        var font = new OcrFontAttributes(fontName, bold, italic, underlined, monospace, serif, smallCaps, pointSize,
                                         fontId);
        var symbols = new List<OcrSymbol>();
        do
        {
            byte[]? symbolBytes = it.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
            if (symbolBytes != null && symbolBytes.Length != 0 && symbolBytes[0] != 0)
            {
                symbols.Add(ReadSymbol(it, symbolBytes, symbolChoices));
            }
            it.Next(PageIteratorLevel.RIL_SYMBOL);
        } while (!it.Empty(PageIteratorLevel.RIL_BLOCK) && !it.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));
        return new OcrWord(wordText, bounds, confidence, language, fromDictionary, numeric, font, symbols.AsReadOnly());
    }

    private static OcrSymbol ReadSymbol(ResultIterator it, byte[] symbolBytes, bool symbolChoices)
    {
        List<(string Text, float Confidence)>? choices = null;
        if (symbolChoices)
        {
            choices = new List<(string Text, float Confidence)>();
            var choiceIterator = new ChoiceIterator(it);
            do
            {
                byte[]? choice = choiceIterator.GetUTF8Text();
                if (choice != null)
                {
                    choices.Add((Encoding.UTF8.GetString(choice), choiceIterator.Confidence()));
                }
            } while (choiceIterator.Next());
        }
        return new OcrSymbol(Encoding.UTF8.GetString(symbolBytes), Box(it, PageIteratorLevel.RIL_SYMBOL),
                             it.Confidence(PageIteratorLevel.RIL_SYMBOL), it.SymbolIsSuperscript(),
                             it.SymbolIsSubscript(), it.SymbolIsDropcap(), choices?.AsReadOnly());
    }

    private static void CloseLine(ParagraphState? paragraph, ref LineState? line)
    {
        if (line != null && paragraph != null && line.HasWords)
        {
            paragraph.Lines.Add(new OcrLine(line.Text, line.Bounds, line.Baseline, line.Confidence,
                                            line.Words.AsReadOnly()));
        }
        line = null;
    }

    private static void CloseParagraph(BlockState? block, ref ParagraphState? paragraph, ref LineState? line)
    {
        CloseLine(paragraph, ref line);
        if (paragraph != null && block != null && paragraph.Lines.Count != 0)
        {
            block.Paragraphs.Add(new OcrParagraph(paragraph.Bounds, paragraph.Justification, paragraph.IsListItem,
                                                  paragraph.Lines.AsReadOnly()));
        }
        paragraph = null;
    }

    private static void CloseBlock(List<OcrBlock> blocks, ref BlockState? block, ref ParagraphState? paragraph,
                                   ref LineState? line)
    {
        CloseParagraph(block, ref paragraph, ref line);
        if (block != null)
        {
            blocks.Add(FinishBlock(block));
        }
        block = null;
    }

    private static OcrBlock FinishBlock(BlockState state)
    {
        return new OcrBlock(state.Type, state.Bounds, state.Polygon, state.Orientation, state.Direction,
                            state.LineOrder, state.Deskew, state.Paragraphs.AsReadOnly());
    }
}
