// Port of the PolyBlockType part of Tesseract 5.5.5 include/tesseract/publictypes.h.
//
// Not ported: the other public enums of publictypes.h (Orientation, WritingDirection,
// TextlineOrder, PageSegMode, ...); they are not used by polyblk / pdblock.

namespace Tesseract.CCStruct;

/// <summary>Mirrors PolyBlockType.</summary>
public enum PolyBlockType
{
    /// <summary>Type is not yet known. Keep as the first element.</summary>
    PT_UNKNOWN,         // Type is not yet known. Keep as the first element.
    /// <summary>Text that lives inside a column.</summary>
    PT_FLOWING_TEXT,    // Text that lives inside a column.
    /// <summary>Text that spans more than one column.</summary>
    PT_HEADING_TEXT,    // Text that spans more than one column.
    /// <summary>Text that is in a cross-column pull-out region.</summary>
    PT_PULLOUT_TEXT,    // Text that is in a cross-column pull-out region.
    /// <summary>Partition belonging to an equation region.</summary>
    PT_EQUATION,        // Partition belonging to an equation region.
    /// <summary>Partition has inline equation.</summary>
    PT_INLINE_EQUATION, // Partition has inline equation.
    /// <summary>Partition belonging to a table region.</summary>
    PT_TABLE,           // Partition belonging to a table region.
    /// <summary>Text-line runs vertically.</summary>
    PT_VERTICAL_TEXT,   // Text-line runs vertically.
    /// <summary>Text that belongs to an image.</summary>
    PT_CAPTION_TEXT,    // Text that belongs to an image.
    /// <summary>Image that lives inside a column.</summary>
    PT_FLOWING_IMAGE,   // Image that lives inside a column.
    /// <summary>Image that spans more than one column.</summary>
    PT_HEADING_IMAGE,   // Image that spans more than one column.
    /// <summary>Image that is in a cross-column pull-out region.</summary>
    PT_PULLOUT_IMAGE,   // Image that is in a cross-column pull-out region.
    /// <summary>Horizontal Line.</summary>
    PT_HORZ_LINE,       // Horizontal Line.
    /// <summary>Vertical Line.</summary>
    PT_VERT_LINE,       // Vertical Line.
    /// <summary>Lies outside of any column.</summary>
    PT_NOISE,           // Lies outside of any column.
    /// <summary>Upstream value PT_COUNT.</summary>
    PT_COUNT,
}

// publictypes.h: the PTIs* inline functions on PolyBlockType.
internal static class PolyBlockTypes
{
    // publictypes.h: PTIsLineType.
    internal static bool PTIsLineType(PolyBlockType type)
    {
        return type == PolyBlockType.PT_HORZ_LINE || type == PolyBlockType.PT_VERT_LINE;
    }

    // publictypes.h: PTIsImageType.
    internal static bool PTIsImageType(PolyBlockType type)
    {
        return type == PolyBlockType.PT_FLOWING_IMAGE || type == PolyBlockType.PT_HEADING_IMAGE ||
               type == PolyBlockType.PT_PULLOUT_IMAGE;
    }

    // publictypes.h: PTIsTextType.
    internal static bool PTIsTextType(PolyBlockType type)
    {
        return type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT ||
               type == PolyBlockType.PT_PULLOUT_TEXT || type == PolyBlockType.PT_TABLE ||
               type == PolyBlockType.PT_VERTICAL_TEXT || type == PolyBlockType.PT_CAPTION_TEXT ||
               type == PolyBlockType.PT_INLINE_EQUATION;
    }

    // publictypes.h: PTIsPulloutType.
    internal static bool PTIsPulloutType(PolyBlockType type)
    {
        return type == PolyBlockType.PT_PULLOUT_IMAGE || type == PolyBlockType.PT_PULLOUT_TEXT;
    }
}
