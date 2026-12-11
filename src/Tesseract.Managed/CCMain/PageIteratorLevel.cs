// Port of the iterator related enums of Tesseract 5.5.5 include/tesseract/publictypes.h:
// PageIteratorLevel, Orientation, WritingDirection, TextlineOrder and kPointsPerInch.
//
// Not ported here: the other enums of publictypes.h that no iterator uses (they are ported where
// they are needed: PageSegMode, OcrEngineMode, PolyBlockType and ParagraphJustification).

namespace Tesseract.CCMain;

/// <summary>Possible levels of the page hierarchy (publictypes.h: PageIteratorLevel).</summary>
public enum PageIteratorLevel
{
    /// <summary>Block of text/image/separator line.</summary>
    RIL_BLOCK,    // Block of text/image/separator line.
    /// <summary>Paragraph within a block.</summary>
    RIL_PARA,     // Paragraph within a block.
    /// <summary>Line within a paragraph.</summary>
    RIL_TEXTLINE, // Line within a paragraph.
    /// <summary>Word within a textline.</summary>
    RIL_WORD,     // Word within a textline.
    /// <summary>Symbol/character within a word.</summary>
    RIL_SYMBOL,   // Symbol/character within a word.
}

/// <summary>Orientation of a block (publictypes.h: Orientation).</summary>
public enum Orientation
{
    /// <summary>Upstream value ORIENTATION_PAGE_UP.</summary>
    ORIENTATION_PAGE_UP = 0,
    /// <summary>Upstream value ORIENTATION_PAGE_RIGHT.</summary>
    ORIENTATION_PAGE_RIGHT = 1,
    /// <summary>Upstream value ORIENTATION_PAGE_DOWN.</summary>
    ORIENTATION_PAGE_DOWN = 2,
    /// <summary>Upstream value ORIENTATION_PAGE_LEFT.</summary>
    ORIENTATION_PAGE_LEFT = 3,
}

/// <summary>Direction of the glyphs within a line (publictypes.h: WritingDirection).</summary>
public enum WritingDirection
{
    /// <summary>Upstream value WRITING_DIRECTION_LEFT_TO_RIGHT.</summary>
    WRITING_DIRECTION_LEFT_TO_RIGHT = 0,
    /// <summary>Upstream value WRITING_DIRECTION_RIGHT_TO_LEFT.</summary>
    WRITING_DIRECTION_RIGHT_TO_LEFT = 1,
    /// <summary>Upstream value WRITING_DIRECTION_TOP_TO_BOTTOM.</summary>
    WRITING_DIRECTION_TOP_TO_BOTTOM = 2,
}

/// <summary>The sequence in which text lines are read (publictypes.h: TextlineOrder).</summary>
public enum TextlineOrder
{
    /// <summary>Upstream value TEXTLINE_ORDER_LEFT_TO_RIGHT.</summary>
    TEXTLINE_ORDER_LEFT_TO_RIGHT = 0,
    /// <summary>Upstream value TEXTLINE_ORDER_RIGHT_TO_LEFT.</summary>
    TEXTLINE_ORDER_RIGHT_TO_LEFT = 1,
    /// <summary>Upstream value TEXTLINE_ORDER_TOP_TO_BOTTOM.</summary>
    TEXTLINE_ORDER_TOP_TO_BOTTOM = 2,
}

/// <summary>Constants of publictypes.h.</summary>
internal static class PublicTypes
{
    // publictypes.h: kPointsPerInch.
    internal const int kPointsPerInch = 72;
}
