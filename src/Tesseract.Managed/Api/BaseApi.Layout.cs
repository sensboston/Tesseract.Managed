// Port of the layout-related TessBaseAPI methods from Tesseract 5.5.5 src/api/baseapi.cpp.
// PSM_AUTO and related modes use AutoPageSeg (CCMain/PageSegMain.cs, M4.12).

using System;
using System.Collections.Generic;
using Tesseract.CCMain;
using Tesseract.CCStruct;
using Tesseract.CCUtil;
using BLOCK_IT = Tesseract.CCUtil.IntrusiveForwardList<Tesseract.CCStruct.BLOCK>.Iterator;

namespace Tesseract;

public sealed partial class TessBaseApi
{
    /// <summary>Mirrors TessBaseAPI::AnalyseLayout.</summary>
    public PageIterator? AnalyseLayout(bool mergeSimilarWords = false)
    {
        if (FindLines() != 0)
        {
            return null;
        }
        if (block_list_!.Empty())
        {
            return null;
        }
        return NewLayoutIterator(mergeSimilarWords);
    }

    // The second half of AnalyseLayout: the results of the blocks that FindLines found, the paragraphs, and an iterator
    // over them.
    private PageIterator NewLayoutIterator(bool mergeSimilarWords)
    {
        page_res_ = new PAGE_RES(mergeSimilarWords, block_list_!, null);
        DetectParagraphs(false);
        PageIterator iterator = new PageIterator(page_res_, tesseract_!, thresholder_!.GetScaleFactor(),
                                thresholder_.GetScaledYResolution(), rect_left_, rect_top_, rect_width_, rect_height_);
        iterator.reduction_ = thresholder_.Reduction;
        return iterator;
    }

    // Not in upstream (OcrEngine.Analyze): AnalyseLayout that tells a failure of the layout analysis (-1) from a page
    // without blocks (0 and a null iterator), and that puts the text blocks in the order of OcrOptions.ColumnReadingOrder
    // as Recognize does. The filter of OcrOptions.DropUnreliableLines needs the confidences of the recognition and is
    // not applied.
    internal int AnalyseLayoutForFacade(out PageIterator? iterator)
    {
        iterator = null;
        if (FindLines() != 0)
        {
            return -1;
        }
        if (block_list_!.Empty())
        {
            return 0;
        }
        iterator = NewLayoutIterator(false);
        if (columnReadingOrder_)
        {
            ColumnOrder.Apply(page_res_!);
            iterator.Begin();
        }
        return 0;
    }

    /// <summary>Mirrors TessBaseAPI::GetTextDirection.</summary>
    public bool GetTextDirection(out int offset, out float slope)
    {
        offset = 0;
        slope = 0.0f;
        PageIterator? it = AnalyseLayout();
        if (it == null)
        {
            return false;
        }
        if (!it.Baseline(PageIteratorLevel.RIL_TEXTLINE, out int x1, out int y1, out int x2, out int y2))
        {
            return false;
        }
        if (x2 <= x1)
        {
            x2 = x1 + 1;
        }
        slope = (float)(y2 - y1) / (x2 - x1);
        offset = (int)(y1 - slope * x1);
        if (!it.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out int left, out int top, out int right, out int bottom))
        {
            return false;
        }
        int leftY = Helpers.IntCastRounded(slope * left + offset);
        int rightY = Helpers.IntCastRounded(slope * right + offset);
        offset += bottom - Math.Max(leftY, rightY);
        slope = -slope;
        offset = rect_height_ - offset;
        return true;
    }

    /// <summary>Mirrors TessBaseAPI::GetBlockTextOrientations.</summary>
    public List<(int orientation, bool verticalWriting)> GetBlockTextOrientations()
    {
        List<(int orientation, bool verticalWriting)> result = new List<(int orientation, bool verticalWriting)>();
        if (block_list_ == null)
        {
            return result;
        }
        BLOCK_IT blockIt = new BLOCK_IT(block_list_);
        for (blockIt.MarkCyclePt(); !blockIt.CycledList(); blockIt.Forward())
        {
            BLOCK block = blockIt.Data();
            POLY_BLOCK? poly = block.pdblk.poly_block();
            if (poly == null)
            {
                throw new InvalidOperationException(
                    "GetBlockTextOrientations requires blocks from automatic page segmentation (PSM_AUTO or PSM_AUTO_OSD); native code dereferences a null poly_block here (undefined behavior).");
            }
            if (!poly.IsText())
            {
                continue;
            }
            FCOORD reRotation = block.re_rotation();
            float reTheta = reRotation.angle();
            FCOORD classifyRotation = block.classify_rotation();
            float classifyTheta = classifyRotation.angle();
            double rotTheta = -(reTheta - classifyTheta) * 2.0 / Math.PI;
            if (rotTheta < 0)
            {
                rotTheta += 4;
            }
            int rotations = (int)(rotTheta + 0.5);
            result.Add((rotations, classifyRotation.y() != 0.0f));
        }
        return result;
    }

    // baseapi.cpp: TessBaseAPI::TextLength.
    internal int TextLength(ref int blobCount)
    {
        if (tesseract_ == null || page_res_ == null)
        {
            return 0;
        }
        PAGE_RES_IT pageResIt = new PAGE_RES_IT(page_res_);
        int totalLength = 2;
        int totalBlobs = 0;
        for (WERD_RES? word = pageResIt.restart_page(); word != null; word = pageResIt.forward())
        {
            WERD_CHOICE? choice = word.best_choice;
            if (choice != null)
            {
                totalBlobs += (int)choice.length() + 2;
                totalLength += choice.unichar_string().Length + 2;
                for (uint i = 0; i < word.reject_map.length(); i++)
                {
                    if (word.reject_map[i].rejected())
                    {
                        totalLength++;
                    }
                }
            }
        }
        blobCount = totalBlobs;
        return totalLength;
    }
}
