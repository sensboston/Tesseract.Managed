// N-gram language identification of recognized text, restricted to a list of candidate languages (tessdata codes).
// The statistics come from the NuGet package SearchPioneer.Lingua (Apache-2.0): a managed port of Lingua, which mixes n-gram
// models of 1 to 5 characters with a few rules, works on short text and is made for a small set of candidate languages.
// The alternatives that were looked at: LanguageDetection (Apache-2.0, an old port of the Java langdetect with 53 profiles,
// weak on short text) and NTextCat (profiles of 2013, no restriction to a candidate set).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Lingua;
using LinguaDetector = Lingua.LanguageDetector;

namespace Tesseract.Managed.Reader.Document;

/// <summary>Identifies the language of a text among candidates.</summary>
public static class LanguageIdentifier
{
    private static readonly Lazy<Dictionary<string, Language>> ByTessCode = new Lazy<Dictionary<string, Language>>(BuildMap);
    private static readonly ConcurrentDictionary<string, LinguaDetector> Detectors = new ConcurrentDictionary<string, LinguaDetector>();

    private static Dictionary<string, Language> BuildMap()
    {
        var map = new Dictionary<string, Language>(StringComparer.OrdinalIgnoreCase);
        foreach (Language language in LanguageInfo.All())
        {
            map[LanguageInfo.IsoCode6393(language).ToString().ToLowerInvariant()] = language;
        }
        // Names in tessdata that differ from ISO 639-3 or that cover more than one Lingua language.
        map["chi_sim"] = Language.Chinese;
        map["chi_tra"] = Language.Chinese;
        map["nor"] = Language.Bokmal;
        return map;
    }

    /// <summary>True if the identifier has statistics for a tessdata language.</summary>
    /// <param name="tessCode">The tessdata code, for example "deu".</param>
    public static bool IsSupported(string tessCode)
    {
        ArgumentNullException.ThrowIfNull(tessCode);
        return ByTessCode.Value.ContainsKey(tessCode);
    }

    /// <summary>
    /// The probability of each candidate that the text is written in it; the probabilities of the supported candidates add up
    /// to 1 for a text that has letters. Candidates that the identifier does not know get 0 and are last.
    /// </summary>
    /// <param name="text">The recognized text.</param>
    /// <param name="candidates">The tessdata codes.</param>
    /// <returns>The candidates with probabilities, the most probable first.</returns>
    public static IReadOnlyList<(string Language, double Probability)> Identify(string text, IReadOnlyCollection<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(candidates);
        var known = new List<(string Code, Language Language)>();
        var unknown = new List<string>();
        foreach (string code in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ByTessCode.Value.TryGetValue(code, out Language language))
            {
                known.Add((code, language));
            }
            else
            {
                unknown.Add(code);
            }
        }

        var result = new List<(string Language, double Probability)>();
        if (known.Count == 1)
        {
            result.Add((known[0].Code, 1.0));
        }
        else if (known.Count > 1 && OperatingSystem.IsBrowser())
        {
            // The browser build of .NET has no Brotli, in which Lingua keeps its statistics. There the candidates are equal
            // here, and the dictionaries of their models decide (LanguageDetector).
            foreach ((string code, Language _) in known)
            {
                result.Add((code, 1.0 / known.Count));
            }
        }
        else if (known.Count > 1)
        {
            // Two tessdata codes may map to one Lingua language (chi_sim and chi_tra): the first one gets the probability.
            Language[] languages = known.Select(k => k.Language).Distinct().OrderBy(l => (int)l).ToArray();
            string key = string.Join(",", languages.Select(l => ((int)l).ToString(System.Globalization.CultureInfo.InvariantCulture)));
            LinguaDetector detector = Detectors.GetOrAdd(key, _ => LanguageDetectorBuilder.FromLanguages(languages).Build());
            IReadOnlyDictionary<Language, double> values = detector.ComputeLanguageConfidenceValues(text);
            var used = new HashSet<Language>();
            foreach ((string code, Language language) in known)
            {
                double p = values.TryGetValue(language, out double value) && used.Add(language) ? value : 0.0;
                result.Add((code, p));
            }
        }
        result.Sort((a, b) => b.Probability.CompareTo(a.Probability));
        foreach (string code in unknown)
        {
            result.Add((code, 0.0));
        }
        return result;
    }
}
