// Port of Tesseract 5.5.5 src/api/pagerenderer.cpp: TessBaseAPI::GetPAGEText and TessPAGERenderer.
//
// Not ported, and why:
// - FitBaselineIntoLinePolygon is under #if 0 in upstream 5.5.5.
// - PT_NOISE diagnostic output and the invalid page_xml_level diagnostic are omitted; the upstream assertion is retained.
// - TessPAGERenderer's wall-clock metadata is retained. Differential tests normalize only Created and LastChange.
// - TessPAGERenderer's FILE output is represented by TessResultRenderer's Stream and memory output.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using PolyBlockType = Tesseract.CCStruct.PolyBlockType;

namespace Tesseract;

/// <summary>PAGE XML text from the recognized page (pagerenderer.cpp: TessBaseAPI::GetPAGEText).</summary>
public sealed partial class TessBaseApi
{
    /// <summary>Gets PAGE XML as UTF-8 bytes (pagerenderer.cpp: TessBaseAPI::GetPAGEText).</summary>
    /// <param name="pageNumber">The page number; upstream accepts it but does not use it in PAGE fragments.</param>
    /// <returns>The PAGE page fragment, or null if recognition fails.</returns>
    public byte[]? GetPAGETextBytes(int pageNumber = 0)
    {
        return GetPAGEText(null, pageNumber);
    }

    /// <summary>Gets PAGE XML text (pagerenderer.cpp: TessBaseAPI::GetPAGEText).</summary>
    /// <param name="pageNumber">The page number; upstream accepts it but does not use it in PAGE fragments.</param>
    /// <returns>The PAGE page fragment, or null if recognition fails.</returns>
    public string? GetPAGEText(int pageNumber = 0)
    {
        byte[]? text = GetPAGETextBytes(pageNumber);
        return text == null ? null : Encoding.UTF8.GetString(text);
    }

    // pagerenderer.cpp: TessBaseAPI::GetPAGEText(ETEXT_DESC *, int).
    // ETEXT_DESC is internal to the current API surface, so this overload is internal as well.
    internal byte[]? GetPAGEText(ETEXT_DESC? monitor, int pageNumber)
    {
        if (tesseract_ == null || ((page_res_ == null || !recognition_done_) && Recognize(monitor) < 0))
        {
            return null;
        }
        if (input_file_.Length == 0)
        {
            SetInputName(null);
        }

        int regionCount = 0;
        int lineCount = 0;
        int wordCount = 0;
        var pageStart = new StringBuilder();
        var readingOrder = new StringBuilder();
        var regionContent = new StringBuilder();
        var lineContent = new StringBuilder();
        var wordContent = new StringBuilder();
        var lineOutput = new StringBuilder();
        var wordOutput = new StringBuilder();
        var pageOutput = new StringBuilder();
        bool hasReadingOrder = false;
        Orientation blockOrientation = Orientation.ORIENTATION_PAGE_UP;
        WritingDirection blockWritingDirection = WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT;
        var blockTopPoints = new List<PagePoint>();
        var blockBottomPoints = new List<PagePoint>();
        var lineTopLtrPoints = new List<PagePoint>();
        var lineBottomLtrPoints = new List<PagePoint>();
        var lineTopRtlPoints = new List<PagePoint>();
        var lineBottomRtlPoints = new List<PagePoint>();
        var wordTopPoints = new List<PagePoint>();
        var wordBottomPoints = new List<PagePoint>();
        var wordBaselinePoints = new List<PagePoint>();
        var lineBaselinePoints = new List<PagePoint>();
        GetBoolVariable("page_xml_polygon", out bool polygonFlag);
        GetIntVariable("page_xml_level", out int levelFlag);
        if (levelFlag != 0 && levelFlag != 1)
        {
            levelFlag = 0;
        }

        pageStart.Append("\t<Page imageFilename=\"");
        if (input_file_.Length != 0)
        {
            pageStart.Append(ApiRendererText.Escape(input_file_));
        }
        pageStart.Append("\" imageWidth=\"").Append(ApiRendererText.N(OutputLength(rect_width_)))
            .Append("\" imageHeight=\"").Append(ApiRendererText.N(OutputLength(rect_height_))).Append("\">\n");
        ulong readingOrderId = HashStdString(input_file_);
        readingOrder.Append("\t\t<ReadingOrder>\n\t\t\t<OrderedGroup id=\"ro")
            .Append(readingOrderId.ToString(CultureInfo.InvariantCulture))
            .Append("\" caption=\"Regions reading order\">\n");

        ResultIterator? resultIterator = GetIterator();
        if (resultIterator == null)
        {
            return null;
        }
        float blockConfidence = 0.0f;
        float lineConfidence = 0.0f;
        FontStyle lineStyle = new FontStyle();
        while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK))
        {
            if (resultIterator.Empty(PageIteratorLevel.RIL_WORD))
            {
                resultIterator.Next(PageIteratorLevel.RIL_WORD);
                continue;
            }

            PolyBlockType blockType = resultIterator.BlockType();
            switch (blockType)
            {
                case PolyBlockType.PT_FLOWING_IMAGE:
                case PolyBlockType.PT_HEADING_IMAGE:
                case PolyBlockType.PT_PULLOUT_IMAGE:
                    pageOutput.Append("\t\t<GraphicRegion id=\"r").Append(ApiRendererText.N(regionCount++))
                        .Append("\">\n\t\t\t");
                    AddBoxToPage(resultIterator, PageIteratorLevel.RIL_BLOCK, pageOutput);
                    pageOutput.Append("\t\t</GraphicRegion>\n");
                    resultIterator.Next(PageIteratorLevel.RIL_BLOCK);
                    continue;
                case PolyBlockType.PT_HORZ_LINE:
                case PolyBlockType.PT_VERT_LINE:
                    pageOutput.Append("\t\t<SeparatorRegion id=\"r").Append(ApiRendererText.N(regionCount++))
                        .Append("\">\n\t\t\t");
                    AddBoxToPage(resultIterator, PageIteratorLevel.RIL_BLOCK, pageOutput);
                    pageOutput.Append("\t\t</SeparatorRegion>\n");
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
                readingOrder.Append("\t\t\t\t<RegionRefIndexed index=\"")
                    .Append(ApiRendererText.N(regionCount)).Append("\" regionRef=\"r")
                    .Append(ApiRendererText.N(regionCount)).Append("\"/>\n");
                hasReadingOrder = true;
                resultIterator.Orientation(out blockOrientation, out blockWritingDirection, out _, out _);
                blockConfidence = resultIterator.Confidence(PageIteratorLevel.RIL_BLOCK) / 100.0f;
                pageOutput.Append("\t\t<TextRegion id=\"r").Append(ApiRendererText.N(regionCount))
                    .Append("\" custom=\"readingOrder {index:").Append(ApiRendererText.N(regionCount)).Append(";} ");
                if (blockWritingDirection != WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT)
                {
                    pageOutput.Append("readingDirection {").Append(WritingDirectionToString(blockWritingDirection)).Append(";} ");
                }
                pageOutput.Append("orientation {").Append(ApiRendererText.N((int)blockOrientation)).Append(";}\">\n\t\t\t");
                if ((!polygonFlag || (blockOrientation != Orientation.ORIENTATION_PAGE_UP &&
                                      blockOrientation != Orientation.ORIENTATION_PAGE_DOWN)) && levelFlag == 0)
                {
                    AddBoxToPage(resultIterator, PageIteratorLevel.RIL_BLOCK, pageOutput);
                }
            }

            WritingDirection writingDirection = blockWritingDirection;
            if (blockWritingDirection != WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM)
            {
                switch (resultIterator.WordDirection())
                {
                    case StrongScriptDirection.DIR_LEFT_TO_RIGHT:
                        writingDirection = WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT;
                        break;
                    case StrongScriptDirection.DIR_RIGHT_TO_LEFT:
                        writingDirection = WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT;
                        break;
                    default:
                        break;
                }
            }
            bool topToBottom = writingDirection == WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM;
            bool skewed = blockOrientation != Orientation.ORIENTATION_PAGE_UP &&
                          blockOrientation != Orientation.ORIENTATION_PAGE_DOWN;

            if (resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_TEXTLINE))
            {
                lineConfidence = resultIterator.Confidence(PageIteratorLevel.RIL_TEXTLINE) / 100.0f;
                lineStyle.bold = true;
                lineStyle.italic = true;
                lineStyle.underlined = true;
                lineStyle.smallCaps = true;
                byte[]? textLineBytes = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_TEXTLINE);
                string textLine = textLineBytes == null ? string.Empty : Encoding.UTF8.GetString(textLineBytes);
                if (textLine.Length != 0 && textLine[textLine.Length - 1] == '\n')
                {
                    textLine = textLine.Substring(0, textLine.Length - 1);
                }
                lineContent.Append(ApiRendererText.Escape(textLine));
                lineOutput.Append("\t\t\t<TextLine id=\"r").Append(ApiRendererText.N(regionCount))
                    .Append("l").Append(ApiRendererText.N(lineCount)).Append("\" ");
                if (writingDirection != WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT &&
                    writingDirection != blockWritingDirection)
                {
                    lineOutput.Append("readingDirection=\"").Append(WritingDirectionToString(writingDirection)).Append("\" ");
                }
                lineOutput.Append("custom=\"readingOrder {index:").Append(ApiRendererText.N(lineCount)).Append(";}\">\n");
                if (levelFlag == 0 && (!polygonFlag || skewed))
                {
                    AddPointToWordPolygon(resultIterator, PageIteratorLevel.RIL_TEXTLINE, lineTopLtrPoints,
                        lineBottomLtrPoints, writingDirection);
                    AddBaselineToPoints(resultIterator, PageIteratorLevel.RIL_TEXTLINE, lineBaselinePoints);
                    if (topToBottom)
                    {
                        lineBaselinePoints = TransposePolygonline(lineBaselinePoints);
                    }
                }
            }

            bool lastWordInLine = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_TEXTLINE, PageIteratorLevel.RIL_WORD);
            bool lastWordInBlock = resultIterator.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, PageIteratorLevel.RIL_WORD);
            float wordConfidence = resultIterator.Confidence(PageIteratorLevel.RIL_WORD) / 100.0f;
            FontStyle wordStyle = GetWordFontStyle(resultIterator);
            lineStyle.bold &= wordStyle.bold;
            lineStyle.italic &= wordStyle.italic;
            lineStyle.underlined &= wordStyle.underlined;
            lineStyle.smallCaps &= wordStyle.smallCaps;

            if (levelFlag > 0)
            {
                wordOutput.Append("\t\t\t\t<Word id=\"r").Append(ApiRendererText.N(regionCount))
                    .Append("l").Append(ApiRendererText.N(lineCount)).Append("w").Append(ApiRendererText.N(wordCount))
                    .Append("\" readingDirection=\"").Append(WritingDirectionToString(writingDirection))
                    .Append("\" custom=\"readingOrder {index:").Append(ApiRendererText.N(wordCount)).Append(";}\">\n");
                if ((!polygonFlag || skewed) || topToBottom)
                {
                    AddPointToWordPolygon(resultIterator, PageIteratorLevel.RIL_WORD, wordTopPoints, wordBottomPoints,
                        writingDirection);
                }
            }
            if (polygonFlag && !skewed && topToBottom && levelFlag == 0)
            {
                AddPointToWordPolygon(resultIterator, PageIteratorLevel.RIL_WORD, wordTopPoints, wordBottomPoints,
                    writingDirection);
            }
            AddBaselineToPoints(resultIterator, PageIteratorLevel.RIL_WORD, wordBaselinePoints);
            do
            {
                byte[]? graphemeBytes = resultIterator.GetUTF8Text(PageIteratorLevel.RIL_SYMBOL);
                if (graphemeBytes != null && graphemeBytes.Length != 0 && graphemeBytes[0] != 0)
                {
                    wordContent.Append(ApiRendererText.Escape(Encoding.UTF8.GetString(graphemeBytes)));
                    if (polygonFlag && !skewed && !topToBottom)
                    {
                        AddPointToWordPolygon(resultIterator, PageIteratorLevel.RIL_SYMBOL, wordTopPoints,
                            wordBottomPoints, writingDirection);
                    }
                }
                resultIterator.Next(PageIteratorLevel.RIL_SYMBOL);
            } while (!resultIterator.Empty(PageIteratorLevel.RIL_BLOCK) &&
                     !resultIterator.IsAtBeginningOf(PageIteratorLevel.RIL_WORD));

            if (levelFlag > 0 || (polygonFlag && !skewed))
            {
                wordTopPoints = RecalculatePolygonline(wordTopPoints, !topToBottom);
                wordBottomPoints = RecalculatePolygonline(wordBottomPoints, topToBottom);
                AppendLinePolygon(lineTopLtrPoints, ref lineTopRtlPoints, wordTopPoints, writingDirection);
                AppendLinePolygon(lineBottomLtrPoints, ref lineBottomRtlPoints, wordBottomPoints, writingDirection);
                wordBottomPoints = ReversePolygonline(wordBottomPoints);
                wordTopPoints.AddRange(wordBottomPoints);
            }
            if (writingDirection == WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT)
            {
                wordBaselinePoints = ReversePolygonline(wordBaselinePoints);
            }
            if (levelFlag > 0)
            {
                wordOutput.Append("\t\t\t\t\t");
                if (topToBottom)
                {
                    wordTopPoints = TransposePolygonline(wordTopPoints);
                }
                AddPointsToPage(wordTopPoints, wordOutput);
                wordOutput.Append("\t\t\t\t\t<TextEquiv index=\"1\" conf=\"")
                    .Append(ApiRendererText.G(wordConfidence, 4)).Append("\">\n")
                    .Append("\t\t\t\t\t\t<Unicode>").Append(wordContent).Append("</Unicode>\n")
                    .Append("\t\t\t\t\t</TextEquiv>\n");
                AddTextStyleToPage(wordStyle, "\t\t\t\t\t", wordOutput);
                wordOutput.Append("\t\t\t\t</Word>\n");
            }
            if (levelFlag > 0 || (polygonFlag && !skewed))
            {
                if (topToBottom)
                {
                    wordBaselinePoints = TransposePolygonline(wordBaselinePoints);
                }
                lineBaselinePoints.AddRange(wordBaselinePoints);
            }
            wordBaselinePoints = NewPolygonline(wordBaselinePoints);
            wordTopPoints = NewPolygonline(wordTopPoints);
            wordBottomPoints = NewPolygonline(wordBottomPoints);
            wordContent.Clear();
            ++wordCount;

            if (lastWordInLine)
            {
                if (lineTopRtlPoints.Count != 0)
                {
                    lineTopLtrPoints.AddRange(lineTopRtlPoints);
                    lineTopRtlPoints = NewPolygonline(lineTopRtlPoints);
                }
                if (lineBottomRtlPoints.Count != 0)
                {
                    lineBottomLtrPoints.AddRange(lineBottomRtlPoints);
                    lineBottomRtlPoints = NewPolygonline(lineBottomRtlPoints);
                }
                if ((polygonFlag && !skewed) || levelFlag > 0)
                {
                    lineTopLtrPoints = RecalculatePolygonline(lineTopLtrPoints, !topToBottom);
                    lineBottomLtrPoints = RecalculatePolygonline(lineBottomLtrPoints, topToBottom);
                    SimplifyLinePolygon(lineTopLtrPoints, 5, !topToBottom);
                    SimplifyLinePolygon(lineBottomLtrPoints, 5, topToBottom);
                    lineBaselinePoints = SortBaseline(lineBaselinePoints);
                    lineBaselinePoints = ClipAndSimplifyBaseline(lineBottomLtrPoints, lineBaselinePoints, writingDirection);
                    UpdateBlockPoints(blockTopPoints, blockBottomPoints, lineTopLtrPoints, lineBottomLtrPoints,
                        lineCount, lastWordInBlock);
                }
                lineBottomLtrPoints = ReversePolygonline(lineBottomLtrPoints);
                lineTopLtrPoints.AddRange(lineBottomLtrPoints);
                lineBottomLtrPoints = NewPolygonline(lineBottomLtrPoints);
                if (levelFlag > 0 && !(polygonFlag && !skewed))
                {
                    lineTopLtrPoints = PolygonToBoxCoords(lineTopLtrPoints);
                }
                lineOutput.Append("\t\t\t\t");
                if (topToBottom)
                {
                    lineTopLtrPoints = TransposePolygonline(lineTopLtrPoints);
                }
                AddPointsToPage(lineTopLtrPoints, lineOutput);
                lineTopLtrPoints = NewPolygonline(lineTopLtrPoints);
                lineOutput.Append("\t\t\t\t");
                if (topToBottom)
                {
                    lineBaselinePoints = TransposePolygonline(lineBaselinePoints);
                }
                AddBaselinePointsToPage(lineBaselinePoints, lineOutput);
                lineBaselinePoints = NewPolygonline(lineBaselinePoints);
                lineOutput.Append(wordOutput);
                wordOutput.Clear();
                lineOutput.Append("\t\t\t\t<TextEquiv index=\"1\" conf=\"")
                    .Append(ApiRendererText.G(lineConfidence, 4)).Append("\">\n")
                    .Append("\t\t\t\t\t<Unicode>").Append(lineContent).Append("</Unicode>\n")
                    .Append("\t\t\t\t</TextEquiv>\n");
                AddTextStyleToPage(lineStyle, "\t\t\t\t", lineOutput);
                lineOutput.Append("\t\t\t</TextLine>\n");
                regionContent.Append(lineContent);
                lineContent.Clear();
                if (!lastWordInBlock)
                {
                    regionContent.Append('\n');
                }
                ++lineCount;
                wordCount = 0;
            }

            if (lastWordInBlock)
            {
                if ((polygonFlag && !skewed) || levelFlag > 0)
                {
                    pageOutput.Append("<Coords points=\"");
                    blockBottomPoints = ReversePolygonline(blockBottomPoints);
                    blockTopPoints.AddRange(blockBottomPoints);
                    if (topToBottom)
                    {
                        blockTopPoints = TransposePolygonline(blockTopPoints);
                    }
                    GetMinMax(blockTopPoints, out float minX, out float minY, out float maxX, out float maxY);
                    pageOutput.Append(ApiRendererText.U((uint)minX)).Append(',').Append(ApiRendererText.U((uint)minY)).Append(' ')
                        .Append(ApiRendererText.U((uint)maxX)).Append(',').Append(ApiRendererText.U((uint)minY)).Append(' ')
                        .Append(ApiRendererText.U((uint)maxX)).Append(',').Append(ApiRendererText.U((uint)maxY)).Append(' ')
                        .Append(ApiRendererText.U((uint)minX)).Append(',').Append(ApiRendererText.U((uint)maxY)).Append("\"/>\n");
                    blockTopPoints = NewPolygonline(blockTopPoints);
                    blockBottomPoints = NewPolygonline(blockBottomPoints);
                }
                pageOutput.Append(lineOutput);
                lineOutput.Clear();
                pageOutput.Append("\t\t\t<TextEquiv index=\"1\" conf=\"")
                    .Append(ApiRendererText.G(blockConfidence, 4)).Append("\">\n")
                    .Append("\t\t\t\t<Unicode>").Append(regionContent).Append("</Unicode>\n")
                    .Append("\t\t\t</TextEquiv>\n")
                    .Append("\t\t</TextRegion>\n");
                regionContent.Clear();
                ++regionCount;
                lineCount = 0;
            }
        }

        if (hasReadingOrder)
        {
            pageStart.Append(readingOrder).Append("\t\t\t</OrderedGroup>\n\t\t</ReadingOrder>\n");
        }
        pageStart.Append(pageOutput).Append("\t</Page>\n");
        return Encoding.UTF8.GetBytes(pageStart.ToString());
    }

    // pagerenderer.cpp: GetSlopeAndOffset. Computes float slope and offset for polyline simplification.
    private static void GetSlopeAndOffset(float x0, float y0, float x1, float y1, out float slope, out float offset)
    {
        slope = (y1 - y0) / (x1 - x0);
        offset = y0 - slope * x0;
    }

    // pagerenderer.cpp: AddPointsToPAGE. Writes a polygonline as integer x,y points.
    private static void AddPointsToPage(List<PagePoint> points, StringBuilder output)
    {
        output.Append("<Coords points=\"");
        for (int index = 0; index < points.Count; ++index)
        {
            PagePoint point = points[index];
            if (index != 0)
            {
                output.Append(' ');
            }
            output.Append(ApiRendererText.N(GetIntegerPoint(point.X))).Append(',')
                .Append(ApiRendererText.N(GetIntegerPoint(point.Y)));
        }
        output.Append("\"/>\n");
    }

    // pagerenderer.cpp: AddPointToWordPolygon. Adds the top and bottom coordinates at the requested level.
    private static void AddPointToWordPolygon(ResultIterator iterator, PageIteratorLevel level,
        List<PagePoint> topPoints, List<PagePoint> bottomPoints, WritingDirection writingDirection)
    {
        iterator.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        if (writingDirection != WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM)
        {
            topPoints.Add(new PagePoint(left, top));
            topPoints.Add(new PagePoint(right, top));
            bottomPoints.Add(new PagePoint(left, bottom));
            bottomPoints.Add(new PagePoint(right, bottom));
        }
        else
        {
            topPoints.Add(new PagePoint(top, right));
            topPoints.Add(new PagePoint(bottom, right));
            bottomPoints.Add(new PagePoint(top, left));
            bottomPoints.Add(new PagePoint(bottom, left));
        }
    }

    // pagerenderer.cpp: TransposePolygonline. Returns a copy with x and y exchanged.
    private static List<PagePoint> TransposePolygonline(List<PagePoint> points)
    {
        var transposed = new List<PagePoint>(points.Count);
        foreach (PagePoint point in points)
        {
            transposed.Add(new PagePoint(point.Y, point.X));
        }
        return transposed;
    }

    // pagerenderer.cpp: ReversePolygonline. Returns the reverse point order.
    private static List<PagePoint> ReversePolygonline(List<PagePoint> points)
    {
        var reversed = new List<PagePoint>(points);
        reversed.Reverse();
        return reversed;
    }

    // pagerenderer.cpp: DestroyAndCreatePta. Starts an empty polygonline after a completed output level.
    private static List<PagePoint> NewPolygonline(List<PagePoint> points)
    {
        return new List<PagePoint>();
    }

    // pagerenderer.cpp: RecalcPolygonline. Builds a top or bottom hull through overlapping point pairs.
    private static List<PagePoint> RecalculatePolygonline(List<PagePoint> points, bool upper)
    {
        GetMinMax(points, out float minX, out _, out float maxX, out _);
        int binCount = (int)(maxX - minX);
        var binLine = new float[binCount + 1];
        for (int index = 0; index <= binCount; ++index)
        {
            binLine[index] = -1.0f;
        }
        if (points.Count == 2)
        {
            return new List<PagePoint>(points);
        }

        int pointIndex = 0;
        do
        {
            GetIntegerPoint(points[pointIndex], out int x0, out int y0);
            GetIntegerPoint(points[pointIndex + 1], out int x1, out int y1);
            for (int index = x0 - (int)minX; index <= x1 - (int)minX; ++index)
            {
                if (!upper)
                {
                    if (binLine[index] == -1.0f || y0 > binLine[index])
                    {
                        binLine[index] = y0;
                    }
                }
                else if (binLine[index] == -1.0f || y0 < binLine[index])
                {
                    binLine[index] = y0;
                }
            }
            pointIndex += 2;
        } while (pointIndex < points.Count - 1);

        var recalculated = new List<PagePoint>();
        int y = (int)binLine[0];
        recalculated.Add(new PagePoint(minX, y));
        for (int index = 1; index <= binCount; ++index)
        {
            if (index == binCount)
            {
                recalculated.Add(new PagePoint(minX + index, y));
                break;
            }
            if (y != (int)binLine[index])
            {
                if (y != -1)
                {
                    recalculated.Add(new PagePoint(minX + index, y));
                }
                y = (int)binLine[index];
                if (y != -1)
                {
                    recalculated.Add(new PagePoint(minX + index, y));
                }
            }
        }
        return recalculated;
    }

    // pagerenderer.cpp: PolygonToBoxCoords. Replaces a single-line polygon by its rectangular hull.
    private static List<PagePoint> PolygonToBoxCoords(List<PagePoint> points)
    {
        GetMinMax(points, out float minX, out float minY, out float maxX, out float maxY);
        return new List<PagePoint>
        {
            new PagePoint(minX, minY),
            new PagePoint(maxX, minY),
            new PagePoint(maxX, maxY),
            new PagePoint(minX, maxY),
        };
    }

    // pagerenderer.cpp: UpdateBlockPoints. Extends the block hull with the current line hull.
    private static void UpdateBlockPoints(List<PagePoint> blockTopPoints, List<PagePoint> blockBottomPoints,
        List<PagePoint> lineTopPoints, List<PagePoint> lineBottomPoints, int lineCount, bool lastWordInBlock)
    {
        if (lineCount == 0 && lastWordInBlock)
        {
            blockTopPoints.AddRange(lineTopPoints);
            blockBottomPoints.AddRange(lineBottomPoints);
        }
        else if (lineCount == 0)
        {
            blockTopPoints.AddRange(lineTopPoints);
            PagePoint bottomLast = lineBottomPoints[lineBottomPoints.Count - 1];
            PagePoint bottomFirst = lineBottomPoints[0];
            blockTopPoints.Add(bottomLast);
            blockBottomPoints.Add(bottomFirst);
        }
        else if (lastWordInBlock)
        {
            blockBottomPoints.Add(lineTopPoints[0]);
            blockBottomPoints.AddRange(lineBottomPoints);
            blockTopPoints.Add(lineTopPoints[lineTopPoints.Count - 1]);
        }
        else
        {
            blockBottomPoints.Add(lineTopPoints[0]);
            blockBottomPoints.Add(lineBottomPoints[0]);
            blockTopPoints.Add(lineTopPoints[lineTopPoints.Count - 1]);
            blockTopPoints.Add(lineBottomPoints[lineBottomPoints.Count - 1]);
        }
    }

    // pagerenderer.cpp: SimplifyLinePolygon. Removes one- and two-point indentations without shrinking the hull.
    private static void SimplifyLinePolygon(List<PagePoint> polyline, int tolerance, bool upper)
    {
        int index = 1;
        while (index <= polyline.Count - 2)
        {
            GetIntegerPoint(polyline[index - 1], out int x0, out int y0);
            GetIntegerPoint(polyline[index], out int x1, out int y1);
            GetIntegerPoint(polyline[index + 1], out int x2, out int y2);
            if (index + 2 < polyline.Count)
            {
                GetIntegerPoint(polyline[index + 2], out int x3, out int y3);
                if (Math.Abs(x3 - x0) <= tolerance * 2)
                {
                    GetSlopeAndOffset(x0, y0, x3, y3, out float slope, out float offset);
                    if (upper && (slope * x1 + offset) < y1 && (slope * x2 + offset) < y2)
                    {
                        polyline.RemoveAt(index + 1);
                        polyline.RemoveAt(index);
                        continue;
                    }
                    if (!upper && (slope * x1 + offset) > y1 && (slope * x2 + offset) > y2)
                    {
                        polyline.RemoveAt(index + 1);
                        polyline.RemoveAt(index);
                        continue;
                    }
                }
            }
            if (Math.Abs(y0 - y1) <= tolerance && Math.Abs(y1 - y2) <= tolerance)
            {
                GetSlopeAndOffset(x0, y0, x2, y2, out float slope, out float offset);
                if (upper && (slope * x1 + offset) <= y1)
                {
                    polyline.RemoveAt(index);
                    continue;
                }
                if (!upper && (slope * x1 + offset) >= y1)
                {
                    polyline.RemoveAt(index);
                    continue;
                }
            }
            if (x1 != x0 && Math.Abs(y1 - y0) < 4 && Math.Abs(x1 - x0) <= tolerance)
            {
                if (upper)
                {
                    float yMin = Math.Min(y0, y1);
                    GetSlopeAndOffset(x0, yMin, x2, y2, out float slope, out float offset);
                    if ((slope * x1 + offset) <= y1)
                    {
                        polyline[index - 1] = new PagePoint(polyline[index - 1].X, yMin);
                        polyline.RemoveAt(index);
                        continue;
                    }
                }
                else
                {
                    float yMax = Math.Max(y0, y1);
                    GetSlopeAndOffset(x0, yMax, x2, y2, out float slope, out float offset);
                    if ((slope * x1 + offset) >= y1)
                    {
                        polyline[index - 1] = new PagePoint(polyline[index - 1].X, yMax);
                        polyline.RemoveAt(index);
                        continue;
                    }
                }
            }
            ++index;
        }
    }

    // pagerenderer.cpp: AddBoxToPAGE. Writes a four-point bounding rectangle.
    private static void AddBoxToPage(ResultIterator iterator, PageIteratorLevel level, StringBuilder output)
    {
        iterator.BoundingBox(level, out int left, out int top, out int right, out int bottom);
        output.Append("<Coords points=\"").Append(ApiRendererText.N(left)).Append(',').Append(ApiRendererText.N(top))
            .Append(' ').Append(ApiRendererText.N(right)).Append(',').Append(ApiRendererText.N(top))
            .Append(' ').Append(ApiRendererText.N(right)).Append(',').Append(ApiRendererText.N(bottom))
            .Append(' ').Append(ApiRendererText.N(left)).Append(',').Append(ApiRendererText.N(bottom)).Append("\"/>\n");
    }

    // pagerenderer.cpp: AppendLinePolygon. Accumulates the line hull in logical reading order.
    private static void AppendLinePolygon(List<PagePoint> leftToRight, ref List<PagePoint> rightToLeft,
        List<PagePoint> current, WritingDirection writingDirection)
    {
        if (writingDirection != WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT)
        {
            if (rightToLeft.Count != 0)
            {
                leftToRight.AddRange(rightToLeft);
                rightToLeft = NewPolygonline(rightToLeft);
            }
            leftToRight.AddRange(current);
        }
        else
        {
            var reversedRun = new List<PagePoint>(current);
            if (rightToLeft.Count != 0)
            {
                reversedRun.AddRange(rightToLeft);
            }
            rightToLeft = reversedRun;
        }
    }

    // pagerenderer.cpp: AddBaselineToPTA. Adds the two baseline endpoints at the selected level.
    private static void AddBaselineToPoints(ResultIterator iterator, PageIteratorLevel level, List<PagePoint> points)
    {
        iterator.Baseline(level, out int x1, out int y1, out int x2, out int y2);
        points.Add(new PagePoint(x1, y1));
        points.Add(new PagePoint(x2, y2));
    }

    // pagerenderer.cpp: AddBaselinePtsToPAGE. Writes baseline endpoints as integer x,y points.
    private static void AddBaselinePointsToPage(List<PagePoint> points, StringBuilder output)
    {
        output.Append("<Baseline points=\"");
        for (int index = 0; index < points.Count; ++index)
        {
            PagePoint point = points[index];
            if (index != 0)
            {
                output.Append(' ');
            }
            output.Append(ApiRendererText.N(GetIntegerPoint(point.X))).Append(',')
                .Append(ApiRendererText.N(GetIntegerPoint(point.Y)));
        }
        output.Append("\"/>\n");
    }

    // pagerenderer.cpp: SortBaseline. Sorts baseline points by x and merges duplicates with the lower y value.
    private static List<PagePoint> SortBaseline(List<PagePoint> baselinePoints)
    {
        StdAlgorithms.Sort(CollectionsMarshal.AsSpan(baselinePoints), (left, right) => left.X < right.X);
        int index = 0;
        do
        {
            PagePoint first = baselinePoints[index];
            PagePoint second = baselinePoints[index + 1];
            if (first.X >= second.X)
            {
                baselinePoints[index] = new PagePoint(first.X, Math.Min(first.Y, second.Y));
                baselinePoints.RemoveAt(index + 1);
            }
            else
            {
                ++index;
            }
        } while (index < baselinePoints.Count - 1);
        return baselinePoints;
    }

    // pagerenderer.cpp: ClipAndSimplifyBaseline. Clips the baseline to its polygon and simplifies it.
    private static List<PagePoint> ClipAndSimplifyBaseline(List<PagePoint> bottomPoints, List<PagePoint> baselinePoints,
        WritingDirection writingDirection)
    {
        GetMinMax(bottomPoints, out float minX, out float minY, out float maxX, out _);
        var clipped = new List<PagePoint>();
        for (int index = 0; index < baselinePoints.Count; ++index)
        {
            float x0 = baselinePoints[index].X;
            float y0 = baselinePoints[index].Y;
            if (x0 < minX)
            {
                if (index + 1 < baselinePoints.Count)
                {
                    float x1 = baselinePoints[index + 1].X;
                    float y1 = baselinePoints[index + 1].Y;
                    if (x1 < minX)
                    {
                        continue;
                    }
                    GetSlopeAndOffset(x0, y0, x1, y1, out float slope, out float offset);
                    y0 = (int)(minX * slope + offset);
                    x0 = minX;
                }
            }
            else if (x0 > maxX)
            {
                if (clipped.Count > 0 && index > 0)
                {
                    float x1 = baselinePoints[index - 1].X;
                    float y1 = baselinePoints[index - 1].Y;
                    GetSlopeAndOffset(x1, y1, x0, y0, out float slope, out float offset);
                    y0 = (int)(maxX * slope + offset);
                    x0 = maxX;
                    clipped.Add(new PagePoint(x0, y0));
                    break;
                }
            }
            clipped.Add(new PagePoint(x0, y0));
        }
        bool upper = writingDirection != WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM;
        SimplifyLinePolygon(clipped, 3, upper);
        SimplifyLinePolygon(clipped, 3, upper);
        if (clipped.Count < 2)
        {
            clipped.Clear();
            clipped.Add(new PagePoint(minX, minY));
            clipped.Add(new PagePoint(maxX, minY));
        }
        return clipped;
    }

    // pagerenderer.cpp: GetWordFontStyle. Gets the styles set on the current word.
    private static FontStyle GetWordFontStyle(ResultIterator iterator)
    {
        iterator.WordFontAttributes(out bool bold, out bool italic, out bool underlined, out _, out _, out bool smallCaps,
            out _, out _);
        return new FontStyle(bold, italic, underlined, smallCaps);
    }

    // pagerenderer.cpp: AddTextStyleToPAGE. Writes style attributes when the current text has any.
    private static void AddTextStyleToPage(FontStyle style, string indent, StringBuilder output)
    {
        if (!style.bold && !style.italic && !style.underlined && !style.smallCaps)
        {
            return;
        }
        output.Append(indent).Append("<TextStyle");
        if (style.bold)
        {
            output.Append(" bold=\"true\"");
        }
        if (style.italic)
        {
            output.Append(" italic=\"true\"");
        }
        if (style.underlined)
        {
            output.Append(" underlined=\"true\"");
        }
        if (style.smallCaps)
        {
            output.Append(" smallCaps=\"true\"");
        }
        output.Append("/>\n");
    }

    // pagerenderer.cpp: WritingDirectionToStr. Converts the writing direction to PAGE terminology.
    private static string WritingDirectionToString(WritingDirection writingDirection)
    {
        return writingDirection switch
        {
            WritingDirection.WRITING_DIRECTION_LEFT_TO_RIGHT => "left-to-right",
            WritingDirection.WRITING_DIRECTION_RIGHT_TO_LEFT => "right-to-left",
            WritingDirection.WRITING_DIRECTION_TOP_TO_BOTTOM => "top-to-bottom",
            _ => "bottom-to-top",
        };
    }

    // pagerenderer.cpp: GetMinMax. Computes the bounds of a point list as Leptonica ptaGetMinMax does.
    private static void GetMinMax(List<PagePoint> points, out float minX, out float minY, out float maxX, out float maxY)
    {
        if (points.Count == 0)
        {
            minX = 0.0f;
            minY = 0.0f;
            maxX = 0.0f;
            maxY = 0.0f;
            return;
        }
        minX = points[0].X;
        minY = points[0].Y;
        maxX = points[0].X;
        maxY = points[0].Y;
        for (int index = 1; index < points.Count; ++index)
        {
            PagePoint point = points[index];
            minX = Math.Min(minX, point.X);
            minY = Math.Min(minY, point.Y);
            maxX = Math.Max(maxX, point.X);
            maxY = Math.Max(maxY, point.Y);
        }
    }

    // pagerenderer.cpp: ptaGetIPt call sites. Leptonica rounds float coordinates to the nearest integer.
    private static int GetIntegerPoint(float value)
    {
        return (int)Math.Floor(value + 0.5f);
    }

    // pagerenderer.cpp: ptaGetIPt call sites. Returns integer x and y coordinates from a polygon point.
    private static void GetIntegerPoint(PagePoint point, out int x, out int y)
    {
        x = GetIntegerPoint(point.X);
        y = GetIntegerPoint(point.Y);
    }

    // pagerenderer.cpp: std::hash<std::string> used for ReadingOrder ids on the GCC native reference.
    // libstdc++ hash_bytes uses the 64-bit MurmurHash2 primitive and seed 0xc70f6907.
    private static ulong HashStdString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        const ulong multiplier = 0xc6a4a7935bd1e995UL;
        ulong hash = 0xc70f6907UL ^ ((ulong)bytes.Length * multiplier);
        int index = 0;
        int remaining = bytes.Length;
        while (remaining >= 8)
        {
            ulong item = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(index, 8));
            item *= multiplier;
            item ^= item >> 47;
            item *= multiplier;
            hash ^= item;
            hash *= multiplier;
            index += 8;
            remaining -= 8;
        }
        if (remaining >= 7)
        {
            hash ^= (ulong)bytes[index + 6] << 48;
        }
        if (remaining >= 6)
        {
            hash ^= (ulong)bytes[index + 5] << 40;
        }
        if (remaining >= 5)
        {
            hash ^= (ulong)bytes[index + 4] << 32;
        }
        if (remaining >= 4)
        {
            hash ^= (ulong)bytes[index + 3] << 24;
        }
        if (remaining >= 3)
        {
            hash ^= (ulong)bytes[index + 2] << 16;
        }
        if (remaining >= 2)
        {
            hash ^= (ulong)bytes[index + 1] << 8;
        }
        if (remaining >= 1)
        {
            hash ^= bytes[index];
            hash *= multiplier;
        }
        hash ^= hash >> 47;
        hash *= multiplier;
        hash ^= hash >> 47;
        return hash;
    }

    // pagerenderer.cpp: FontStyle local structure.
    private struct FontStyle
    {
        internal bool bold;
        internal bool italic;
        internal bool underlined;
        internal bool smallCaps;

        internal FontStyle(bool bold, bool italic, bool underlined, bool smallCaps)
        {
            this.bold = bold;
            this.italic = italic;
            this.underlined = underlined;
            this.smallCaps = smallCaps;
        }
    }

    // pagerenderer.cpp: local points stored in Leptonica PTA objects.
    private readonly struct PagePoint
    {
        internal readonly float X;
        internal readonly float Y;

        internal PagePoint(float x, float y)
        {
            X = x;
            Y = y;
        }
    }
}

/// <summary>Renders recognized results as PAGE XML (pagerenderer.cpp: TessPAGERenderer).</summary>
public sealed class TessPAGERenderer : TessResultRenderer
{
    private bool begin_document_;

    /// <summary>Writes to outputbase + ".page.xml", or to standard output for "-" and "stdout".</summary>
    /// <param name="outputbase">The output file name without the extension.</param>
    public TessPAGERenderer(string outputbase)
        : base(outputbase, "page.xml")
    {
        begin_document_ = false;
    }

    /// <summary>Writes to a stream.</summary>
    /// <param name="output">The output stream.</param>
    /// <param name="leaveOpen">If true, disposal leaves the stream open.</param>
    public TessPAGERenderer(Stream output, bool leaveOpen = false)
        : base(output, "page.xml", leaveOpen)
    {
        begin_document_ = false;
    }

    /// <summary>Writes to an in-memory buffer returned by GetOutputBytes.</summary>
    public TessPAGERenderer()
        : base("page.xml")
    {
        begin_document_ = false;
    }

    // pagerenderer.cpp: TessPAGERenderer::BeginDocumentHandler.
    /// <inheritdoc />
    protected override bool BeginDocumentHandler()
    {
        begin_document_ = true;
        return true;
    }

    // pagerenderer.cpp: TessPAGERenderer::AddImageHandler.
    /// <inheritdoc />
    protected override bool AddImageHandler(TessBaseApi api)
    {
        if (begin_document_)
        {
            AppendString(
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
                "<PcGts xmlns=\"http://schema.primaresearch.org/PAGE/gts/pagecontent/2019-07-15\" " +
                "xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
                "xsi:schemaLocation=\"http://schema.primaresearch.org/PAGE/gts/pagecontent/2019-07-15 " +
                "http://schema.primaresearch.org/PAGE/gts/pagecontent/2019-07-15/pagecontent.xsd\">\n" +
                "\t<Metadata");
            string inputName = api.InputName;
            if (inputName.StartsWith("http:", StringComparison.Ordinal) ||
                inputName.StartsWith("https:", StringComparison.Ordinal) ||
                inputName.StartsWith("ftp:", StringComparison.Ordinal) ||
                inputName.StartsWith("ssh:", StringComparison.Ordinal))
            {
                AppendString(" externalRef=\"");
                AppendString(ApiRendererText.Escape(inputName));
                AppendString("\" ");
            }
            AppendString(">\n\t\t<Creator>Tesseract - ");
            AppendString(TessBaseApi.Version());
            string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            AppendString("</Creator>\n\t\t<Created>");
            AppendString(now);
            AppendString("</Created>\n\t\t<LastChange>");
            AppendString(now);
            AppendString("</LastChange>\n\t</Metadata>\n");
            begin_document_ = false;
        }

        byte[]? text = api.GetPAGETextBytes(ImageNum);
        if (text == null)
        {
            return false;
        }
        AppendData(text, text.Length);
        return true;
    }

    // pagerenderer.cpp: TessPAGERenderer::EndDocumentHandler.
    /// <inheritdoc />
    protected override bool EndDocumentHandler()
    {
        AppendString("</PcGts>\n");
        return true;
    }
}
