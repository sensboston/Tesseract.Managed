// Tables for the language codes of tessdata: the two letter code for the metadata of the exports and the script of the language.
using System;
using System.Collections.Generic;

namespace Tesseract.Managed.Reader.Document;

/// <summary>The language codes of tessdata (ISO 639-2/3 mostly) and what the Reader needs to know about them.</summary>
public static class LanguageCodes
{
    private static readonly Dictionary<string, string> Iso1 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["eng"] = "en", ["rus"] = "ru", ["deu"] = "de", ["fra"] = "fr", ["spa"] = "es", ["ita"] = "it", ["por"] = "pt",
        ["nld"] = "nl", ["pol"] = "pl", ["ukr"] = "uk", ["bel"] = "be", ["bul"] = "bg", ["ces"] = "cs", ["slk"] = "sk",
        ["slv"] = "sl", ["hrv"] = "hr", ["srp"] = "sr", ["mkd"] = "mk", ["hun"] = "hu", ["ron"] = "ro", ["tur"] = "tr",
        ["ell"] = "el", ["heb"] = "he", ["ara"] = "ar", ["fas"] = "fa", ["urd"] = "ur", ["hin"] = "hi", ["mar"] = "mr",
        ["nep"] = "ne", ["ben"] = "bn", ["tam"] = "ta", ["tel"] = "te", ["kan"] = "kn", ["mal"] = "ml", ["guj"] = "gu",
        ["pan"] = "pa", ["tha"] = "th", ["jpn"] = "ja", ["kor"] = "ko", ["chi_sim"] = "zh-Hans", ["chi_tra"] = "zh-Hant",
        ["vie"] = "vi", ["swe"] = "sv", ["dan"] = "da", ["nor"] = "no", ["fin"] = "fi", ["est"] = "et", ["lav"] = "lv",
        ["lit"] = "lt", ["ind"] = "id", ["msa"] = "ms", ["cat"] = "ca", ["lat"] = "la", ["isl"] = "is", ["eus"] = "eu",
        ["afr"] = "af", ["sqi"] = "sq", ["glg"] = "gl", ["gle"] = "ga", ["cym"] = "cy", ["mlt"] = "mt", ["hye"] = "hy",
        ["kat"] = "ka", ["kaz"] = "kk", ["mon"] = "mn", ["aze"] = "az", ["uzb"] = "uz", ["swa"] = "sw", ["tgl"] = "tl",
        ["yid"] = "yi", ["amh"] = "am", ["khm"] = "km", ["lao"] = "lo", ["mya"] = "my", ["sin"] = "si", ["bod"] = "bo",
    };

    // The script of a language, as the names of the script models (script/Latin.traineddata and so on).
    private static readonly Dictionary<string, string> Scripts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["rus"] = "Cyrillic", ["ukr"] = "Cyrillic", ["bel"] = "Cyrillic", ["bul"] = "Cyrillic", ["srp"] = "Cyrillic",
        ["mkd"] = "Cyrillic", ["kaz"] = "Cyrillic", ["mon"] = "Cyrillic", ["tgk"] = "Cyrillic", ["kir"] = "Cyrillic",
        ["uzb_cyrl"] = "Cyrillic", ["aze_cyrl"] = "Cyrillic", ["srp_latn"] = "Latin", ["uzb"] = "Latin",
        ["ell"] = "Greek", ["grc"] = "Greek", ["ara"] = "Arabic", ["fas"] = "Arabic", ["urd"] = "Arabic",
        ["pus"] = "Arabic", ["uig"] = "Arabic", ["snd"] = "Arabic", ["heb"] = "Hebrew", ["yid"] = "Hebrew",
        ["hin"] = "Devanagari", ["mar"] = "Devanagari", ["nep"] = "Devanagari", ["san"] = "Devanagari",
        ["chi_sim"] = "HanS", ["chi_sim_vert"] = "HanS_vert", ["chi_tra"] = "HanT", ["chi_tra_vert"] = "HanT_vert",
        ["jpn"] = "Japanese", ["jpn_vert"] = "Japanese_vert", ["kor"] = "Hangul", ["kor_vert"] = "Hangul_vert",
        ["tha"] = "Thai", ["ben"] = "Bengali", ["asm"] = "Bengali", ["tam"] = "Tamil", ["tel"] = "Telugu",
        ["kan"] = "Kannada", ["mal"] = "Malayalam", ["guj"] = "Gujarati", ["pan"] = "Gurmukhi", ["hye"] = "Armenian",
        ["kat"] = "Georgian", ["khm"] = "Khmer", ["lao"] = "Lao", ["mya"] = "Myanmar", ["sin"] = "Sinhala",
        ["bod"] = "Tibetan", ["amh"] = "Ethiopic", ["tir"] = "Ethiopic", ["syr"] = "Syriac", ["div"] = "Thaana",
        ["ori"] = "Oriya", ["chr"] = "Cherokee", ["iku"] = "Canadian_Aboriginal", ["frk"] = "Fraktur",
        ["vie"] = "Vietnamese",
    };

    /// <summary>The two letter (or script tagged) code of a tessdata language for metadata; "und" if it is not known.</summary>
    /// <param name="tessCode">The tessdata code, for example "rus".</param>
    public static string ToIso1(string tessCode)
    {
        ArgumentNullException.ThrowIfNull(tessCode);
        if (Iso1.TryGetValue(tessCode, out string? code))
        {
            return code;
        }
        // The variants like "srp_latn" or "uzb_cyrl": the part before the underscore.
        int underscore = tessCode.IndexOf('_');
        if (underscore > 0 && Iso1.TryGetValue(tessCode.Substring(0, underscore), out code))
        {
            return code;
        }
        return tessCode.Length == 2 ? tessCode.ToLowerInvariant() : "und";
    }

    /// <summary>The script of a tessdata language: "Latin", "Cyrillic", "HanS" and so on (the names of the script models).</summary>
    /// <param name="tessCode">The tessdata code, for example "rus".</param>
    public static string ScriptOf(string tessCode)
    {
        ArgumentNullException.ThrowIfNull(tessCode);
        return Scripts.TryGetValue(tessCode, out string? script) ? script : "Latin";
    }
}
