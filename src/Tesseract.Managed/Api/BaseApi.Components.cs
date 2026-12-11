// Port of the component-image API methods from Tesseract 5.5.5 src/api/baseapi.cpp.
// Leptonica.Managed has Pix but not the native Boxa/Pixa containers, so this internal API returns
// an ordered managed sequence with the same coordinates, pixels and optional identifiers.

using System.Collections.Generic;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;

namespace Tesseract;

/// <summary>
/// One component of GetComponentImages (and GetRegions, GetTextlines and so on): the managed form of one entry of
/// the Boxa, Pixa and block and paragraph id arrays that upstream returns.
/// </summary>
/// <param name="Left">Left edge of the box.</param>
/// <param name="Top">Top edge of the box.</param>
/// <param name="Right">Right edge of the box (exclusive).</param>
/// <param name="Bottom">Bottom edge of the box (exclusive).</param>
/// <param name="Image">The pixels of the component (the binary image, or the original image when raw images are requested).</param>
/// <param name="BlockId">Index of the block the component belongs to (upstream blockids).</param>
/// <param name="ParagraphId">Index of the paragraph within the block (upstream paraids).</param>
public readonly record struct BaseApiComponent(int Left, int Top, int Right, int Bottom, Pix? Image,
                                               int BlockId, int ParagraphId);

public sealed partial class TessBaseApi
{
    /// <summary>Mirrors TessBaseAPI::GetRegions.</summary>
    public List<BaseApiComponent>? GetRegions()
    {
        return GetComponentImages(PageIteratorLevel.RIL_BLOCK, false, false, 0);
    }

    /// <summary>Mirrors TessBaseAPI::GetTextlines.</summary>
    public List<BaseApiComponent>? GetTextlines(bool rawImage, int rawPadding)
    {
        return GetComponentImages(PageIteratorLevel.RIL_TEXTLINE, true, rawImage, rawPadding);
    }

    /// <summary>Mirrors TessBaseAPI::GetTextlines (thresholded-image convenience overload).</summary>
    public List<BaseApiComponent>? GetTextlines()
    {
        return GetTextlines(false, 0);
    }

    /// <summary>Mirrors TessBaseAPI::GetStrips.</summary>
    public List<BaseApiComponent>? GetStrips()
    {
        return GetComponentImages(PageIteratorLevel.RIL_TEXTLINE, false, false, 0);
    }

    /// <summary>Mirrors TessBaseAPI::GetWords.</summary>
    public List<BaseApiComponent>? GetWords()
    {
        return GetComponentImages(PageIteratorLevel.RIL_WORD, true, false, 0);
    }

    /// <summary>Mirrors TessBaseAPI::GetConnectedComponents.</summary>
    public List<BaseApiComponent>? GetConnectedComponents()
    {
        return GetComponentImages(PageIteratorLevel.RIL_SYMBOL, true, false, 0);
    }

    /// <summary>Mirrors TessBaseAPI::GetComponentImages.</summary>
    public List<BaseApiComponent>? GetComponentImages(PageIteratorLevel level, bool textOnly, bool rawImage,
                                                          int rawPadding)
    {
        PageIterator? pageIt = GetIterator();
        if (pageIt == null)
        {
            pageIt = AnalyseLayout();
        }
        if (pageIt == null)
        {
            return null;
        }

        int componentCount = 0;
        do
        {
            if (HasComponent(pageIt, level, textOnly, rawImage, rawPadding, out _, out _, out _, out _))
            {
                componentCount++;
            }
        }
        while (pageIt.Next(level));

        List<BaseApiComponent> components = new List<BaseApiComponent>(componentCount);
        int blockId = 0;
        int paragraphId = 0;
        pageIt.Begin();
        do
        {
            if (HasComponent(pageIt, level, textOnly, rawImage, rawPadding, out int left, out int top,
                             out int right, out int bottom))
            {
                Pix? pix;
                if (rawImage)
                {
                    pix = pageIt.GetImage(level, rawPadding, GetInputImage(), out _, out _);
                }
                else
                {
                    pix = pageIt.GetBinaryImage(level);
                }
                components.Add(new BaseApiComponent(left, top, right, bottom, pix, blockId, paragraphId));
                if (pageIt.IsAtFinalElement(PageIteratorLevel.RIL_PARA, level))
                {
                    paragraphId++;
                }
                if (pageIt.IsAtFinalElement(PageIteratorLevel.RIL_BLOCK, level))
                {
                    blockId++;
                    paragraphId = 0;
                }
            }
        }
        while (pageIt.Next(level));
        return components;
    }

    // baseapi.cpp: TessBaseAPI::GetComponentImages bounding-box and text filter.
    private static bool HasComponent(PageIterator pageIt, PageIteratorLevel level, bool textOnly,
                                     bool rawImage, int rawPadding, out int left, out int top, out int right,
                                     out int bottom)
    {
        bool hasBox;
        if (rawImage)
        {
            hasBox = pageIt.BoundingBox(level, rawPadding, out left, out top, out right, out bottom);
        }
        else
        {
            hasBox = pageIt.BoundingBoxInternal(level, out left, out top, out right, out bottom);
        }
        return hasBox && (!textOnly || PolyBlockTypes.PTIsTextType(pageIt.BlockType()));
    }
}
