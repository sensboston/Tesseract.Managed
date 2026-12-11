// Port of Tesseract 5.5.5 src/ccstruct/fontinfo.h: struct FontInfo, the part that the result
// iterators read.
//
// Not ported: FontSpacingInfo, the spacing vector (init_spacing, add_spacing, get_spacing),
// Serialize / DeSerialize and the FontInfoTable. The LSTM build makes a FontInfo only in
// font_style_pass of lstm_font_attributes (CCMain/FontStyle.cs: fonts without a name), so
// WERD_RES::fontinfo stays null otherwise; LTRResultIterator::WordFontAttributes reads the class.

namespace Tesseract.CCStruct;

/// <summary>Properties of a font: boldness, italicness, fixed pitch, serif, fraktur (fontinfo.h: FontInfo).</summary>
internal sealed class FontInfo
{
    // fontinfo.h: FontInfo::name. A null name is a font without a name.
    internal string? name;

    // fontinfo.h: FontInfo::properties.
    internal uint properties;

    // fontinfo.h: FontInfo::universal_id. A field reserved for the initialization process.
    internal int universal_id;

    // fontinfo.h: FontInfo::FontInfo.
    internal FontInfo()
    {
        name = null;
        properties = 0;
        universal_id = 0;
    }

    // fontinfo.h: FontInfo::operator==.
    // Fonts without a name are only equal to themselves.
    public static bool operator ==(FontInfo? lhs, FontInfo? rhs)
    {
        if (ReferenceEquals(lhs, rhs))
        {
            return true;
        }
        if (lhs is null || rhs is null)
        {
            return false;
        }
        if (lhs.name == null || rhs.name == null)
        {
            return false;
        }
        return string.Equals(lhs.name, rhs.name, System.StringComparison.Ordinal);
    }

    // fontinfo.h: FontInfo::operator!= (the negation of operator==).
    public static bool operator !=(FontInfo? lhs, FontInfo? rhs)
    {
        return !(lhs == rhs);
    }

    public override bool Equals(object? obj)
    {
        return obj is FontInfo other && this == other;
    }

    public override int GetHashCode()
    {
        return name == null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this) : name.GetHashCode();
    }

    // fontinfo.h: FontInfo::is_italic.
    internal bool is_italic()
    {
        return (properties & 1) != 0;
    }

    // fontinfo.h: FontInfo::is_bold.
    internal bool is_bold()
    {
        return (properties & 2) != 0;
    }

    // fontinfo.h: FontInfo::is_fixed_pitch.
    internal bool is_fixed_pitch()
    {
        return (properties & 4) != 0;
    }

    // fontinfo.h: FontInfo::is_serif.
    internal bool is_serif()
    {
        return (properties & 8) != 0;
    }

    // fontinfo.h: FontInfo::is_fraktur.
    internal bool is_fraktur()
    {
        return (properties & 16) != 0;
    }
}
