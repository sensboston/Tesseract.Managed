// Port of the PageSegMode part of Tesseract 5.5.5 include/tesseract/publictypes.h: the enum and the
// inline PSM_* predicates on it.
//
// Not ported: the other public enums of publictypes.h that no ported file uses yet.

namespace Tesseract;

/// <summary>Page segmentation modes (publictypes.h: PageSegMode).</summary>
public enum PageSegMode
{
    /// <summary>Orientation and script detection only.</summary>
    PSM_OSD_ONLY = 0,
    /// <summary>Automatic page segmentation with orientation and script detection. (OSD)</summary>
    PSM_AUTO_OSD = 1,
    /// <summary>Automatic page segmentation, but no OSD, or OCR.</summary>
    PSM_AUTO_ONLY = 2,
    /// <summary>Fully automatic page segmentation, but no OSD.</summary>
    PSM_AUTO = 3,
    /// <summary>Assume a single column of text of variable sizes.</summary>
    PSM_SINGLE_COLUMN = 4,
    /// <summary>Assume a single uniform block of vertically aligned text.</summary>
    PSM_SINGLE_BLOCK_VERT_TEXT = 5,
    /// <summary>Assume a single uniform block of text. (Default.)</summary>
    PSM_SINGLE_BLOCK = 6,
    /// <summary>Treat the image as a single text line.</summary>
    PSM_SINGLE_LINE = 7,
    /// <summary>Treat the image as a single word.</summary>
    PSM_SINGLE_WORD = 8,
    /// <summary>Treat the image as a single word in a circle.</summary>
    PSM_CIRCLE_WORD = 9,
    /// <summary>Treat the image as a single character.</summary>
    PSM_SINGLE_CHAR = 10,
    /// <summary>Find as much text as possible in no particular order.</summary>
    PSM_SPARSE_TEXT = 11,
    /// <summary>Sparse text with orientation and script det.</summary>
    PSM_SPARSE_TEXT_OSD = 12,
    /// <summary>Treat the image as a single text line, bypassing hacks that are Tesseract-specific.</summary>
    PSM_RAW_LINE = 13,
    /// <summary>Number of enum entries.</summary>
    PSM_COUNT,
}

// publictypes.h: the PSM_* inline functions.
internal static class PageSegModes
{
    // publictypes.h: PSM_OSD_ENABLED.
    internal static bool PSM_OSD_ENABLED(PageSegMode pageseg_mode)
    {
        return pageseg_mode <= PageSegMode.PSM_AUTO_OSD || pageseg_mode == PageSegMode.PSM_SPARSE_TEXT_OSD;
    }

    // publictypes.h: PSM_ORIENTATION_ENABLED.
    internal static bool PSM_ORIENTATION_ENABLED(PageSegMode pageseg_mode)
    {
        return pageseg_mode <= PageSegMode.PSM_AUTO || pageseg_mode == PageSegMode.PSM_SPARSE_TEXT_OSD;
    }

    // publictypes.h: PSM_COL_FIND_ENABLED.
    internal static bool PSM_COL_FIND_ENABLED(PageSegMode pageseg_mode)
    {
        return pageseg_mode >= PageSegMode.PSM_AUTO_OSD && pageseg_mode <= PageSegMode.PSM_AUTO;
    }

    // publictypes.h: PSM_SPARSE.
    internal static bool PSM_SPARSE(PageSegMode pageseg_mode)
    {
        return pageseg_mode == PageSegMode.PSM_SPARSE_TEXT || pageseg_mode == PageSegMode.PSM_SPARSE_TEXT_OSD;
    }

    // publictypes.h: PSM_BLOCK_FIND_ENABLED.
    internal static bool PSM_BLOCK_FIND_ENABLED(PageSegMode pageseg_mode)
    {
        return pageseg_mode >= PageSegMode.PSM_AUTO_OSD && pageseg_mode <= PageSegMode.PSM_SINGLE_COLUMN;
    }

    // publictypes.h: PSM_LINE_FIND_ENABLED.
    internal static bool PSM_LINE_FIND_ENABLED(PageSegMode pageseg_mode)
    {
        return pageseg_mode >= PageSegMode.PSM_AUTO_OSD && pageseg_mode <= PageSegMode.PSM_SINGLE_BLOCK;
    }

    // publictypes.h: PSM_WORD_FIND_ENABLED.
    internal static bool PSM_WORD_FIND_ENABLED(PageSegMode pageseg_mode)
    {
        return (pageseg_mode >= PageSegMode.PSM_AUTO_OSD && pageseg_mode <= PageSegMode.PSM_SINGLE_LINE) ||
               pageseg_mode == PageSegMode.PSM_SPARSE_TEXT || pageseg_mode == PageSegMode.PSM_SPARSE_TEXT_OSD;
    }
}
