// The .NET facade (layer 2): the manifest of the models that OcrModelStore can fetch. No counterpart in upstream.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Tesseract;

// One .traineddata file of tessdata_fast or tessdata_best at the pinned commit.
internal sealed class ModelManifestEntry
{
    internal ModelManifestEntry(ModelVariant variant, string language, string path, long size, string sha256)
    {
        Variant = variant;
        Language = language;
        Path = path;
        Size = size;
        Sha256 = sha256;
    }

    // The language as the engine names it: "eng", or "script/Latin" for a script model.
    internal string Language { get; }

    // The path in the repository, for example "eng.traineddata" or "script/Latin.traineddata".
    internal string Path { get; }

    internal long Size { get; }

    // Lower case hex.
    internal string Sha256 { get; }

    internal ModelVariant Variant { get; }
}

// The embedded list of the files of the pinned commits (ModelManifest.tsv, made by tools/models/make-manifest.sh). The
// format is plain lines: "commit<TAB>variant<TAB>sha" and "variant<TAB>path<TAB>size<TAB>sha256"; lines that start with
// '#' are comments. A line format and no JSON keeps the code free of reflection (trimming and NativeAOT).
internal sealed class ModelManifest
{
    private const string ResourceName = "Tesseract.ModelManifest.tsv";

    private static readonly Lazy<ModelManifest> Embedded = new Lazy<ModelManifest>(LoadEmbedded);

    private readonly Dictionary<ModelVariant, string> commits_ = new Dictionary<ModelVariant, string>();
    private readonly Dictionary<ModelVariant, Dictionary<string, ModelManifestEntry>> entries_ =
        new Dictionary<ModelVariant, Dictionary<string, ModelManifestEntry>>();
    private readonly Dictionary<ModelVariant, IReadOnlyList<string>> languages_ =
        new Dictionary<ModelVariant, IReadOnlyList<string>>();

    private ModelManifest()
    {
    }

    // The manifest that is built into the assembly.
    internal static ModelManifest Default => Embedded.Value;

    // Reads a manifest from its text.
    internal static ModelManifest Parse(string text)
    {
        var manifest = new ModelManifest();
        foreach (ModelVariant variant in new[] { ModelVariant.Fast, ModelVariant.Best })
        {
            manifest.entries_[variant] = new Dictionary<string, ModelManifestEntry>(StringComparer.Ordinal);
        }
        using var reader = new StringReader(text);
        string? line;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) != null)
        {
            lineNumber++;
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            string[] fields = line.Split('\t');
            if (fields[0] == "commit" && fields.Length == 3)
            {
                manifest.commits_[ParseVariant(fields[1], lineNumber)] = fields[2];
                continue;
            }
            if (fields.Length != 4 || !fields[1].EndsWith(".traineddata", StringComparison.Ordinal))
            {
                throw new FormatException("Model manifest, line " + lineNumber.ToString(CultureInfo.InvariantCulture) + ": bad line.");
            }
            ModelVariant variant = ParseVariant(fields[0], lineNumber);
            string language = fields[1].Substring(0, fields[1].Length - ".traineddata".Length);
            long size = long.Parse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture);
            manifest.entries_[variant][language] = new ModelManifestEntry(variant, language, fields[1], size, fields[3]);
        }
        foreach (ModelVariant variant in new[] { ModelVariant.Fast, ModelVariant.Best })
        {
            var names = new List<string>(manifest.entries_[variant].Keys);
            names.Sort(StringComparer.Ordinal);
            manifest.languages_[variant] = names.AsReadOnly();
        }
        return manifest;
    }

    // The sorted language codes of a variant.
    internal IReadOnlyList<string> Languages(ModelVariant variant)
    {
        return languages_[variant];
    }

    // The entry of a language, or null when the pinned commit has no such model.
    internal ModelManifestEntry? Find(string language, ModelVariant variant)
    {
        return entries_[variant].TryGetValue(language, out ModelManifestEntry? entry) ? entry : null;
    }

    // The URL of a file: the only host is raw.githubusercontent.com, the commit is pinned.
    internal string Url(ModelManifestEntry entry)
    {
        string repository = entry.Variant == ModelVariant.Best ? "tessdata_best" : "tessdata_fast";
        return "https://raw.githubusercontent.com/tesseract-ocr/" + repository + "/" + commits_[entry.Variant] + "/" + entry.Path;
    }

    private static ModelVariant ParseVariant(string name, int lineNumber)
    {
        return name switch
        {
            "fast" => ModelVariant.Fast,
            "best" => ModelVariant.Best,
            _ => throw new FormatException("Model manifest, line " + lineNumber.ToString(CultureInfo.InvariantCulture) + ": unknown variant."),
        };
    }

    private static ModelManifest LoadEmbedded()
    {
        using Stream? stream = typeof(ModelManifest).Assembly.GetManifestResourceStream(ResourceName);
        if (stream == null)
        {
            throw new InvalidOperationException("The model manifest is not built into the assembly.");
        }
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
