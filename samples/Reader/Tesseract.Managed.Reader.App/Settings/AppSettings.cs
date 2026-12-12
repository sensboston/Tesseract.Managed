using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tesseract.Managed.Reader.Settings;

/// <summary>
/// What the user chose and the app remembers between sessions: the folder with the models, fast or best, the number of
/// threads and the languages the text may contain. Stored as a small JSON file in the user's application data folder.
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// The folder with the .traineddata files. It can also hold the two folders tessdata_fast and tessdata_best; then
    /// <see cref="UseBestModels"/> picks one of them.
    /// </summary>
    public string TessdataDir { get; set; } = "";

    /// <summary>True to prefer the "best" models (more accurate, slower) when the folder has both kinds; the default.</summary>
    public bool UseBestModels { get; set; } = true;

    /// <summary>The number of pages recognized at the same time; 0 means one per processor.</summary>
    public int Threads { get; set; }

    /// <summary>The languages the automatic choice picks from (codes such as "rus" and "eng"); empty means all installed.</summary>
    public List<string> ExpectedLanguages { get; set; } = new();

    /// <summary>True to detect the languages among the expected ones before recognition; false to use <see cref="ManualLanguages"/>.</summary>
    public bool AutoLanguage { get; set; } = true;

    /// <summary>The languages chosen by hand, the main one first, for example "rus" then "eng".</summary>
    public List<string> ManualLanguages { get; set; } = new();

    /// <summary>The combinations chosen by hand lately, the last one first, as "rus+eng".</summary>
    public List<string> RecentLanguages { get; set; } = new();

    // The most combinations kept in RecentLanguages.
    private const int MaxRecent = 6;

    /// <summary>
    /// The languages Autoselect picks from: the ticked ones that are installed, or all installed when fewer than two are ticked
    /// (with one there is nothing to choose: a Russian book would be read as English).
    /// </summary>
    public IReadOnlyList<string> AutoCandidates(IReadOnlyList<string> installed)
    {
        List<string> ticked = ExpectedLanguages.Where(installed.Contains).ToList();
        return ticked.Count >= 2 ? ticked : installed;
    }

    /// <summary>Uses the given languages as they are, and puts them first in <see cref="RecentLanguages"/>.</summary>
    public void ChooseManual(IReadOnlyList<string> codes)
    {
        AutoLanguage = false;
        ManualLanguages = codes.ToList();
        string key = string.Join("+", codes);
        RecentLanguages.Remove(key);
        RecentLanguages.Insert(0, key);
        if (RecentLanguages.Count > MaxRecent)
        {
            RecentLanguages.RemoveRange(MaxRecent, RecentLanguages.Count - MaxRecent);
        }
    }

    /// <summary>Recognize on the server of the site when there is one (browser head); false to recognize in the browser.</summary>
    public bool UseServer { get; set; } = true;

    /// <summary>The width of the panel of the recognized text, in units of the window.</summary>
    public double TextPanelWidth { get; set; } = 380;

    /// <summary>The folder of the last Open and Export dialogs.</summary>
    public string LastFolder { get; set; } = "";

    /// <summary>The path of the settings file.</summary>
    public static string FilePath
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(root))
            {
                root = AppContext.BaseDirectory;
            }
            return Path.Combine(root, "Tesseract.Managed.Reader", "settings.json");
        }
    }

    /// <summary>
    /// Keeps the settings somewhere else than in a file: the browser has no file that lasts, so it sets this to its local
    /// storage. Read gives the JSON text or null.
    /// </summary>
    public static (Func<string?> Read, Action<string> Write)? TextStore { get; set; }

    /// <summary>Reads the settings; a missing or damaged file gives the defaults. The folder next to the program is the default for the models.</summary>
    public static AppSettings Load(string? path = null)
    {
        AppSettings settings = new();
        try
        {
            string file = path ?? FilePath;
            string? json = path == null && TextStore != null ? TextStore.Value.Read() : File.Exists(file) ? File.ReadAllText(file) : null;
            if (json != null)
            {
                settings = JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            settings = new AppSettings();
        }
        // Older settings kept the languages chosen by hand in ExpectedLanguages.
        if (!settings.AutoLanguage && settings.ManualLanguages.Count == 0 && settings.ExpectedLanguages.Count > 0)
        {
            settings.ManualLanguages = settings.ExpectedLanguages.ToList();
        }
        if (string.IsNullOrEmpty(settings.TessdataDir))
        {
            // The app comes with the English and Russian models in tessdata next to the program.
            if (Directory.Exists(BundledModels))
            {
                settings.TessdataDir = BundledModels;
            }
        }
        return settings;
    }

    /// <summary>Writes the settings; errors are ignored, the next start just uses the defaults.</summary>
    public void Save(string? path = null)
    {
        try
        {
            string json = JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings);
            if (path == null && TextStore != null)
            {
                TextStore.Value.Write(json);
                return;
            }
            string file = path ?? FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing to do: the settings are a convenience.
        }
    }

    /// <summary>The folder with the models that come with the app (English and Russian).</summary>
    public static string BundledModels => Path.Combine(AppContext.BaseDirectory, "tessdata");

    /// <summary>
    /// The folder that holds the traineddata files to use now, or null if there are none. A chosen folder without models
    /// (moved, deleted, a removable disk) gives way to the models that come with the app, so that recognition still works.
    /// </summary>
    public string? ResolveModelFolder()
    {
        return ModelFolder.Resolve(TessdataDir, UseBestModels) ?? ModelFolder.Resolve(BundledModels, UseBestModels);
    }
}

/// <summary>JSON for the settings, generated at build time so that the app can be trimmed.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext
{
}

/// <summary>Finds the models in a tessdata folder.</summary>
public static class ModelFolder
{
    /// <summary>
    /// The folder with the .traineddata files: the folder itself, or its best / fast subfolder (the model packages copy
    /// to tessdata/best and tessdata/fast) or tessdata_best / tessdata_fast subfolder.
    /// </summary>
    public static string? Resolve(string dir, bool preferBest)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return null;
        }
        string[] best = { Path.Combine(dir, "best"), Path.Combine(dir, "tessdata_best") };
        string[] fast = { Path.Combine(dir, "fast"), Path.Combine(dir, "tessdata_fast") };
        string[] order = preferBest ? [.. best, .. fast, dir] : [.. fast, .. best, dir];
        return order.FirstOrDefault(HasModels);
    }

    /// <summary>True if the folder has both a fast and a best set, so that the choice makes a difference.</summary>
    public static bool HasBothKinds(string dir)
    {
        return !string.IsNullOrWhiteSpace(dir)
               && ((HasModels(Path.Combine(dir, "best")) && HasModels(Path.Combine(dir, "fast")))
                   || (HasModels(Path.Combine(dir, "tessdata_best")) && HasModels(Path.Combine(dir, "tessdata_fast"))));
    }

    /// <summary>The language codes of the models in a folder, sorted. The orientation model "osd" is not a language.</summary>
    public static IReadOnlyList<string> Languages(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return Array.Empty<string>();
        }
        return Directory.EnumerateFiles(folder, "*.traineddata")
                        .Select(Path.GetFileNameWithoutExtension)
                        .Where(n => !string.IsNullOrEmpty(n) && !n!.Equals("osd", StringComparison.OrdinalIgnoreCase))
                        .Select(n => n!)
                        .Order(StringComparer.Ordinal)
                        .ToList();
    }

    private static bool HasModels(string folder)
    {
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.traineddata").Any();
    }
}
