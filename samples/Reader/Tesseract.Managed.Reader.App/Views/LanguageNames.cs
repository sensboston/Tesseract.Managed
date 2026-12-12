using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tesseract.Managed.Reader.Document;

namespace Tesseract.Managed.Reader.Views;

/// <summary>The English names of the tessdata languages, for the lists the user picks from.</summary>
public static class LanguageNames
{
    // The names of the common languages, and of the codes the culture data does not name well. The browser build has no
    // culture data at all (InvariantGlobalization), so the common ones must be here.
    private static readonly Dictionary<string, string> Special = new(StringComparer.Ordinal)
    {
        ["eng"] = "English", ["rus"] = "Russian", ["spa"] = "Spanish", ["deu"] = "German", ["fra"] = "French",
        ["ita"] = "Italian", ["por"] = "Portuguese", ["nld"] = "Dutch", ["pol"] = "Polish", ["ukr"] = "Ukrainian",
        ["bel"] = "Belarusian", ["bul"] = "Bulgarian", ["ces"] = "Czech", ["slk"] = "Slovak", ["srp"] = "Serbian",
        ["hrv"] = "Croatian", ["slv"] = "Slovenian", ["ron"] = "Romanian", ["hun"] = "Hungarian", ["fin"] = "Finnish",
        ["swe"] = "Swedish", ["nor"] = "Norwegian", ["dan"] = "Danish", ["isl"] = "Icelandic", ["est"] = "Estonian",
        ["lav"] = "Latvian", ["lit"] = "Lithuanian", ["ell"] = "Greek", ["tur"] = "Turkish", ["heb"] = "Hebrew",
        ["ara"] = "Arabic", ["fas"] = "Persian", ["hin"] = "Hindi", ["jpn"] = "Japanese", ["kor"] = "Korean",
        ["vie"] = "Vietnamese", ["tha"] = "Thai", ["ind"] = "Indonesian", ["kaz"] = "Kazakh", ["lat"] = "Latin",
        ["chi_sim"] = "Chinese Simplified",
        ["chi_tra"] = "Chinese Traditional",
        ["chi_sim_vert"] = "Chinese Simplified, vertical",
        ["chi_tra_vert"] = "Chinese Traditional, vertical",
        ["jpn_vert"] = "Japanese, vertical",
        ["kor_vert"] = "Korean, vertical",
        ["frk"] = "Fraktur",
        ["enm"] = "English, Middle",
        ["frm"] = "French, Middle",
        ["grc"] = "Greek, Ancient",
        ["ita_old"] = "Italian, Old",
        ["spa_old"] = "Spanish, Old",
        ["deu_latf"] = "German, Fraktur",
        ["srp_latn"] = "Serbian, Latin",
        ["uzb_cyrl"] = "Uzbek, Cyrillic",
        ["aze_cyrl"] = "Azerbaijani, Cyrillic",
        ["equ"] = "Math equations",
    };

    /// <summary>The name of a language, for example "Russian" for "rus"; the code itself if it has no known name.</summary>
    public static string Of(string code)
    {
        if (Special.TryGetValue(code, out string? name))
        {
            return name;
        }
        string iso = LanguageCodes.ToIso1(code);
        if (iso != "und")
        {
            try
            {
                CultureInfo culture = CultureInfo.GetCultureInfo(iso);
                // An unknown culture comes back with its code as the name.
                if (!string.Equals(culture.EnglishName, iso, StringComparison.OrdinalIgnoreCase) &&
                    !culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal))
                {
                    return culture.EnglishName;
                }
            }
            catch (CultureNotFoundException)
            {
                // Falls through to the code.
            }
        }
        return code;
    }

    /// <summary>The names of a combination, as the lists show it: "English; Russian".</summary>
    public static string Of(IEnumerable<string> codes)
    {
        return string.Join("; ", codes.Select(Of));
    }
}
