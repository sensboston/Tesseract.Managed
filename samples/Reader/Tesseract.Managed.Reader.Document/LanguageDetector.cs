// Language detection for a scanned book, in the two steps agreed for the Reader sample.
//
// Step 1, the script: a few text lines of the first pages are found with a layout pass, cut out of the page image and read with
// the script models of tessdata (script/Latin, script/Cyrillic, ...). The script whose model reads the lines with the highest
// confidence wins. A candidate language whose script has no script model is tried with its own language model instead.
//
// Step 2, the language inside the script: the recognized text goes to the n-gram identification (LanguageIdentifier), restricted
// to the candidates of the script. The best ones are read again with their own language models and the share of words that
// the dictionary knows is measured. The score is 0.6 * n-gram probability + 0.4 * share of dictionary words.
//
// Mixed text: a second language is added when the text has a notable share of letters of another script that one of the
// candidates uses (rus + eng), or when a second language of the same script has a score within 15 percent of the best one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Tesseract.CCMain;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

/// <summary>The score of one candidate language.</summary>
/// <param name="Language">The tessdata code, for example "rus".</param>
/// <param name="NGramProbability">The probability from the n-gram identification of the recognized text, 0 to 1.</param>
/// <param name="DictionaryShare">The share of the words of the sample that the dictionary of the language knows, 0 to 1; 0 if not measured.</param>
/// <param name="Score">The combined score that the choice is based on, 0 to 1.</param>
public sealed record LanguageScore(string Language, double NGramProbability, double DictionaryShare, double Score);

/// <summary>The outcome of the detection.</summary>
/// <param name="Script">The script that won step 1 ("Latin", "Cyrillic", ...).</param>
/// <param name="Languages">The languages to give to the engine, best first, for example "rus" and "eng"; never empty.</param>
/// <param name="Scores">The scores of the candidates of the script, best first.</param>
/// <param name="SampleText">The text of the sample that the language identification worked on; empty if nothing was read.</param>
public sealed record LanguageDetectionResult(string Script, IReadOnlyList<string> Languages,
                                             IReadOnlyList<LanguageScore> Scores, string SampleText);

/// <summary>Finds the language of a book from a few pages.</summary>
public sealed class LanguageDetector
{
    // The lines the sample needs, and how many pages are analysed at a time to get them.
    private const int SampleLines = 6;
    private const int MaxSamplePages = 2;

    // The layout pass works on a copy of the page that is not longer than this.
    private const int LayoutLongSide = 1800;

    // A page with less ink than this share of its pixels is blank.
    private const double BlankInk = 0.002;

    // Share of the letters of another script from which the script is a second language.
    private const double SecondScriptShare = 0.10;

    // The most candidates that are read again with their language models for the dictionary share.
    private const int DictionaryCandidates = 3;

    private readonly string dir_;

    /// <summary>Makes a detector over a tessdata directory.</summary>
    /// <param name="tessdataDir">The directory with the .traineddata files; script models may be in it or in its "script" subdirectory.</param>
    public LanguageDetector(string tessdataDir)
    {
        ArgumentNullException.ThrowIfNull(tessdataDir);
        dir_ = tessdataDir;
    }

    /// <summary>The language codes of the installed models (script models and osd excluded), sorted.</summary>
    /// <param name="tessdataDir">The directory.</param>
    public static IReadOnlyList<string> InstalledLanguages(string tessdataDir)
    {
        ArgumentNullException.ThrowIfNull(tessdataDir);
        if (!Directory.Exists(tessdataDir))
        {
            return Array.Empty<string>();
        }
        var codes = new List<string>();
        foreach (string file in Directory.EnumerateFiles(tessdataDir, "*.traineddata"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            // Languages have lower case codes; the script models (Latin, HanS) start with a capital letter.
            if (name.Length > 0 && char.IsLower(name[0]) && !string.Equals(name, "osd", StringComparison.Ordinal) &&
                !string.Equals(name, "equ", StringComparison.Ordinal))
            {
                codes.Add(name);
            }
        }
        codes.Sort(StringComparer.Ordinal);
        return codes;
    }

    /// <summary>The installed script models ("Latin", "Cyrillic", ...), sorted; they are in the directory or in its "script" subdirectory.</summary>
    /// <param name="tessdataDir">The directory.</param>
    public static IReadOnlyList<string> InstalledScripts(string tessdataDir)
    {
        ArgumentNullException.ThrowIfNull(tessdataDir);
        var scripts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string directory in new[] { tessdataDir, Path.Combine(tessdataDir, "script") })
        {
            if (!Directory.Exists(directory))
            {
                continue;
            }
            foreach (string file in Directory.EnumerateFiles(directory, "*.traineddata"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.Length > 0 && char.IsUpper(name[0]))
                {
                    scripts.Add(name);
                }
            }
        }
        return scripts.ToList();
    }

    /// <summary>Detects the language.</summary>
    /// <param name="pages">The page images, read in order until the pages that are not blank give enough text lines.</param>
    /// <param name="candidates">The languages the text may contain; null or empty means every installed language.</param>
    /// <param name="cancellationToken">Cancels the detection.</param>
    /// <returns>The result.</returns>
    /// <exception cref="InvalidOperationException">No language model is installed.</exception>
    public LanguageDetectionResult Detect(IReadOnlyList<Pix> pages, IReadOnlyCollection<string>? candidates = null,
                                          CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        IReadOnlyList<string> installed = InstalledLanguages(dir_);
        List<string> candidateList = (candidates == null || candidates.Count == 0
                                          ? installed
                                          : candidates.Where(c => installed.Contains(c, StringComparer.Ordinal)).ToList())
                                         .Distinct(StringComparer.Ordinal).ToList();
        if (candidateList.Count == 0)
        {
            throw new InvalidOperationException("None of the candidate languages is installed in " + dir_);
        }
        if (candidateList.Count == 1)
        {
            return new LanguageDetectionResult(LanguageCodes.ScriptOf(candidateList[0]), candidateList, Array.Empty<LanguageScore>(),
                                               string.Empty);
        }

        var models = new Dictionary<string, OcrModel>(StringComparer.Ordinal);
        List<Pix> lines = SampleLineImages(pages, candidateList[0], cancellationToken);
        if (lines.Count == 0)
        {
            return new LanguageDetectionResult(LanguageCodes.ScriptOf(candidateList[0]), new[] { candidateList[0] },
                                               Array.Empty<LanguageScore>(), string.Empty);
        }

        // Step 1: the script.
        (string Script, string Text) best = ChooseScript(lines, candidateList, models, cancellationToken);

        // Step 2: the language inside the script.
        List<string> inScript = candidateList.Where(c => LanguageCodes.ScriptOf(c) == best.Script).ToList();
        if (inScript.Count == 0)
        {
            inScript = candidateList;
        }
        List<LanguageScore> scores = ScoreLanguages(best.Text, inScript, lines, models, cancellationToken);
        var chosen = new List<string> { scores[0].Language };

        // Mixed text: letters of another script, or a second language of the same script that scores as well.
        string? other = OtherScriptLanguage(best.Text, best.Script, candidateList);
        if (other != null)
        {
            chosen.Add(other);
        }
        // (Not in the browser: without the n-gram statistics there, see LanguageIdentifier, the rule has no ground.)
        else if (!OperatingSystem.IsBrowser() && scores.Count > 1 && scores[1].NGramProbability >= 0.25 &&
                 scores[1].Score >= 0.85 * scores[0].Score)
        {
            chosen.Add(scores[1].Language);
        }
        return new LanguageDetectionResult(best.Script, chosen, scores, best.Text);
    }

    // ---- sample ----

    private static bool IsBlank(Pix grey)
    {
        Pix binary = grey.ConvertTo1(128);
        double ink = binary.CountPixels(null);
        return ink < BlankInk * binary.Width * binary.Height;
    }

    // The text lines of the pages that are not blank, two pages at a time until the sample has enough lines: the first pages
    // of a scanned book are often a cover, a library stamp or a title with a word or two, too little for the n-grams.
    // A layout pass on a reduced copy finds the lines, the crops come from the full image.
    private List<Pix> SampleLineImages(IReadOnlyList<Pix> pages, string layoutLanguage, CancellationToken cancellationToken)
    {
        var lines = new List<Pix>();
        var batch = new List<Pix>();
        int perPage = Math.Max(2, SampleLines / MaxSamplePages);
        foreach (Pix page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Pix grey = page.ConvertTo8(false);
            if (IsBlank(grey))
            {
                continue;
            }
            batch.Add(grey);
            if (batch.Count < MaxSamplePages)
            {
                continue;
            }
            AddLines(batch, layoutLanguage, perPage, lines, cancellationToken);
            batch.Clear();
            if (lines.Count >= SampleLines)
            {
                return lines;
            }
        }
        AddLines(batch, layoutLanguage, perPage, lines, cancellationToken);
        return lines;
    }

    // The lines of a few pages, analysed at the same time; the lines keep the order of the pages.
    private void AddLines(List<Pix> batch, string layoutLanguage, int perPage, List<Pix> lines, CancellationToken cancellationToken)
    {
        var perPageLines = new List<Pix>[batch.Count];
        Parallel.For(0, batch.Count, new ParallelOptions { CancellationToken = cancellationToken },
                     i => perPageLines[i] = PageLineImages(batch[i], layoutLanguage, perPage, cancellationToken));
        foreach (List<Pix> pageLines in perPageLines)
        {
            lines.AddRange(pageLines);
        }
    }

    // The longest text lines of one page, cut out of the full image. Only the layout of the page is analysed, nothing is
    // recognized: the lines are read later, and a whole page would take several times longer.
    private List<Pix> PageLineImages(Pix page, string layoutLanguage, int perPage, CancellationToken cancellationToken)
    {
        var lines = new List<Pix>();
        cancellationToken.ThrowIfCancellationRequested();
        float scale = Math.Min(1f, LayoutLongSide / (float)Math.Max(page.Width, page.Height));
        Pix small = scale < 1f ? page.Scale(scale, scale) : page;
        using var api = new TessBaseApi();
        if (api.Init(dir_, layoutLanguage) != 0)
        {
            return lines;
        }
        api.SetImage(small);
        PageIterator? it = api.AnalyseLayout();
        if (it == null)
        {
            return lines;
        }
        var candidates = new List<(int Left, int Top, int Width, int Height)>();
        it.Begin();
        do
        {
            PolyBlockType type = it.BlockType();
            if (type != PolyBlockType.PT_FLOWING_TEXT && type != PolyBlockType.PT_HEADING_TEXT &&
                type != PolyBlockType.PT_PULLOUT_TEXT)
            {
                continue;
            }
            if (it.BoundingBox(PageIteratorLevel.RIL_TEXTLINE, out int left, out int top, out int right, out int bottom))
            {
                int width = right - left;
                int height = bottom - top;
                // About a dozen letters or more: a line of text, not a page number or a stray mark.
                if (height > 4 && width >= 6 * height)
                {
                    candidates.Add((left, top, width, height));
                }
            }
        }
        while (it.Next(PageIteratorLevel.RIL_TEXTLINE));
        // The longest lines are the most text-like ones; they are taken in the order of the page.
        foreach (var line in candidates.OrderByDescending(l => l.Width).Take(perPage).OrderBy(l => l.Top))
        {
            int pad = Math.Max(2, line.Height / 4);
            int x = (int)Math.Round((line.Left - pad) / scale);
            int y = (int)Math.Round((line.Top - pad) / scale);
            int w = (int)Math.Round((line.Width + 2 * pad) / scale);
            int h = (int)Math.Round((line.Height + 2 * pad) / scale);
            Pix? crop = page.ClipRectangle(Box.Create(Math.Max(0, x), Math.Max(0, y), w, h), out _);
            if (crop != null)
            {
                lines.Add(crop);
            }
        }
        return lines;
    }

    // ---- step 1 ----

    private (string Script, string Text) ChooseScript(List<Pix> lines, List<string> candidates, Dictionary<string, OcrModel> models,
                                                      CancellationToken cancellationToken)
    {
        IReadOnlyList<string> scriptModels = InstalledScripts(dir_);
        var recognizers = new List<(string Script, string Model, bool IsScriptModel)>();
        foreach (string script in candidates.Select(LanguageCodes.ScriptOf).Distinct(StringComparer.Ordinal))
        {
            if (scriptModels.Contains(script, StringComparer.Ordinal))
            {
                recognizers.Add((script, script, true));
            }
            else
            {
                // No model for the script: the candidates of the script read the lines themselves.
                foreach (string language in candidates.Where(c => LanguageCodes.ScriptOf(c) == script))
                {
                    recognizers.Add((script, language, false));
                }
            }
        }

        (string Script, string Text) best = (LanguageCodes.ScriptOf(candidates[0]), string.Empty);
        double bestConfidence = double.MinValue;
        foreach ((string script, string modelName, bool isScript) in recognizers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OcrModel model = isScript ? LoadScript(modelName, models) : LoadLanguage(modelName, models);
            (double confidence, string text) = ReadLines(model, lines, cancellationToken);
            if (confidence > bestConfidence)
            {
                bestConfidence = confidence;
                best = (script, text);
            }
        }
        return best;
    }

    // Reads the line images with one model: the mean confidence weighted by the length of the lines, and the text.
    private static (double Confidence, string Text) ReadLines(OcrModel model, List<Pix> lines, CancellationToken cancellationToken)
    {
        using var engine = new OcrEngine(model, new OcrOptions { PageSegMode = PageSegMode.PSM_SINGLE_LINE });
        double weighted = 0;
        double weight = 0;
        var text = new List<string>();
        foreach (Pix line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OcrPage page = engine.Recognize(line);
            string lineText = page.Text.Trim();
            if (lineText.Length == 0)
            {
                continue;
            }
            weighted += page.MeanConfidence * lineText.Length;
            weight += lineText.Length;
            text.Add(lineText);
        }
        return (weight > 0 ? weighted / weight : 0, string.Join("\n", text));
    }

    // ---- step 2 ----

    private List<LanguageScore> ScoreLanguages(string text, List<string> candidates, List<Pix> lines,
                                               Dictionary<string, OcrModel> models, CancellationToken cancellationToken)
    {
        IReadOnlyList<(string Language, double Probability)> probabilities = LanguageIdentifier.Identify(text, candidates);
        var scores = new List<LanguageScore>();
        for (int i = 0; i < probabilities.Count; i++)
        {
            (string language, double probability) = probabilities[i];
            double share = 0;
            // Only the best candidates are read again: loading a model and reading the lines is the expensive part. With one
            // candidate there is nothing to decide, with the others the dictionary decides when the n-grams are not sure.
            if (candidates.Count > 1 && i < DictionaryCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                share = DictionaryShare(LoadLanguage(language, models), lines, cancellationToken);
            }
            scores.Add(new LanguageScore(language, probability, share, 0.6 * probability + 0.4 * share));
        }
        scores.Sort((a, b) => b.Score.CompareTo(a.Score));
        return scores;
    }

    // The share of the words (three letters or more) that the dictionary of the model knows.
    private static double DictionaryShare(OcrModel model, List<Pix> lines, CancellationToken cancellationToken)
    {
        using var engine = new OcrEngine(model, new OcrOptions { PageSegMode = PageSegMode.PSM_SINGLE_LINE });
        int words = 0;
        int known = 0;
        foreach (Pix line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OcrPage page = engine.Recognize(line);
            foreach (OcrBlock block in page.Blocks)
            {
                foreach (OcrWord word in block.Paragraphs.SelectMany(p => p.Lines).SelectMany(l => l.Words))
                {
                    if (word.Text.Count(char.IsLetter) < 3)
                    {
                        continue;
                    }
                    words++;
                    if (word.IsFromDictionary)
                    {
                        known++;
                    }
                }
            }
        }
        return words == 0 ? 0 : (double)known / words;
    }

    // A candidate of another script when the text has a notable share of the letters of that script.
    internal static string? OtherScriptLanguage(string text, string script, List<string> candidates)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int letters = 0;
        foreach (char c in text)
        {
            if (!char.IsLetter(c))
            {
                continue;
            }
            letters++;
            string letterScript = ScriptOfLetter(c);
            counts[letterScript] = counts.TryGetValue(letterScript, out int n) ? n + 1 : 1;
        }
        if (letters < 20)
        {
            return null;
        }
        string? bestOther = null;
        int bestCount = 0;
        foreach (KeyValuePair<string, int> pair in counts)
        {
            if (pair.Key == script || pair.Value < SecondScriptShare * letters || pair.Value <= bestCount)
            {
                continue;
            }
            if (candidates.Any(c => LanguageCodes.ScriptOf(c) == pair.Key))
            {
                bestOther = pair.Key;
                bestCount = pair.Value;
            }
        }
        if (bestOther == null)
        {
            return null;
        }
        var ofScript = candidates.Where(c => LanguageCodes.ScriptOf(c) == bestOther).ToList();
        string otherText = new string(text.Where(c => char.IsLetter(c) ? ScriptOfLetter(c) == bestOther : char.IsWhiteSpace(c)).ToArray());
        return LanguageIdentifier.Identify(otherText, ofScript)[0].Language;
    }

    // The script of a letter by its Unicode block, with the names of the script models.
    internal static string ScriptOfLetter(char c)
    {
        if (c < 0x0250 || (c >= 0x1E00 && c <= 0x1EFF))
        {
            return "Latin";
        }
        if ((c >= 0x0400 && c <= 0x052F) || (c >= 0x2DE0 && c <= 0x2DFF) || (c >= 0xA640 && c <= 0xA69F))
        {
            return "Cyrillic";
        }
        if ((c >= 0x0370 && c <= 0x03FF) || (c >= 0x1F00 && c <= 0x1FFF))
        {
            return "Greek";
        }
        if (c >= 0x0590 && c <= 0x05FF)
        {
            return "Hebrew";
        }
        if ((c >= 0x0600 && c <= 0x06FF) || (c >= 0x0750 && c <= 0x077F) || (c >= 0xFB50 && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF))
        {
            return "Arabic";
        }
        if (c >= 0x0900 && c <= 0x097F)
        {
            return "Devanagari";
        }
        if (c >= 0x0E00 && c <= 0x0E7F)
        {
            return "Thai";
        }
        if ((c >= 0xAC00 && c <= 0xD7AF) || (c >= 0x1100 && c <= 0x11FF) || (c >= 0x3130 && c <= 0x318F))
        {
            return "Hangul";
        }
        if (c >= 0x3040 && c <= 0x30FF)
        {
            return "Japanese";
        }
        if ((c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF))
        {
            return "HanS";
        }
        return "Other";
    }

    // ---- models ----

    private OcrModel LoadLanguage(string language, Dictionary<string, OcrModel> models)
    {
        string key = "lang:" + language;
        if (!models.TryGetValue(key, out OcrModel? model))
        {
            model = OcrModel.Load(dir_, language);
            models[key] = model;
        }
        return model;
    }

    private OcrModel LoadScript(string script, Dictionary<string, OcrModel> models)
    {
        string key = "script:" + script;
        if (!models.TryGetValue(key, out OcrModel? model))
        {
            string directory = File.Exists(Path.Combine(dir_, script + ".traineddata")) ? dir_ : Path.Combine(dir_, "script");
            model = OcrModel.Load(directory, script);
            models[key] = model;
        }
        return model;
    }
}
