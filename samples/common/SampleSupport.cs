// Shared helpers of the CLI samples: argument parsing, the repo root, the default model and the sample images.
// Every sample project includes this one file; the samples themselves only use the public facade.
using System;
using System.Collections.Generic;
using System.IO;
using Tesseract;

namespace Samples;

// A tiny parser: "--name value" options, "--flag" switches (listed by the sample), everything else is positional.
internal sealed class SampleArgs
{
    private readonly Dictionary<string, string> options_ = new(StringComparer.OrdinalIgnoreCase);

    public SampleArgs(string[] args, params string[] switches)
    {
        var flags = new HashSet<string>(switches, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                Positional.Add(args[i]);
            }
            else if (flags.Contains(args[i][2..]))
            {
                options_[args[i][2..]] = "true";
            }
            else if (i + 1 < args.Length)
            {
                options_[args[i][2..]] = args[++i];
            }
            else
            {
                Sample.Fail("The option " + args[i] + " needs a value.");
            }
        }
    }

    public List<string> Positional { get; } = new();

    public bool Has(string name) => options_.ContainsKey(name);

    public string? Get(string name) => options_.TryGetValue(name, out string? value) ? value : null;

    public string Get(string name, string fallback) => Get(name) ?? fallback;
}

internal static class Sample
{
    // The folder with Tesseract.Managed.slnx, found by walking up from the executable (then from the current folder).
    public static string? RepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Tesseract.Managed.slnx")))
                {
                    return dir.FullName;
                }
            }
        }
        return null;
    }

    // The folder of the sample images (samples/images in the repo).
    public static string ImageFolder()
    {
        string? root = RepoRoot();
        string path = root == null ? "images" : Path.Combine(root, "samples", "images");
        if (!Directory.Exists(path))
        {
            Fail("The sample image folder " + path + " is not found. Run the sample from the repo or give an image.");
        }
        return path;
    }

    // One of the sample images, for example "phototest.tif".
    public static string ImageFile(string name)
    {
        string path = Path.Combine(ImageFolder(), name);
        if (!File.Exists(path))
        {
            Fail("The sample image " + path + " is not found.");
        }
        return path;
    }

    // A folder for the files that a sample writes: --out, or artifacts/samples-out in the repo.
    public static string OutDir(SampleArgs args)
    {
        string root = RepoRoot() ?? Directory.GetCurrentDirectory();
        string dir = args.Get("out") ?? Path.Combine(root, "artifacts", "samples-out");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // The folder of the traineddata files: --tessdata, or the model cache of OcrModelStore. The best models of the
    // languages in --lang (default eng) are downloaded into the cache on the first run and checked against the manifest;
    // --models fast takes the fast ones (smaller and quicker, less accurate).
    public static string TessdataDir(SampleArgs args)
    {
        if (args.Get("tessdata") is string given)
        {
            if (!Directory.Exists(given))
            {
                Fail("The model folder " + given + " is not found.");
            }
            return given;
        }
        var store = new OcrModelStore(OcrModelStore.DefaultCacheDirectory);
        ModelVariant variant = args.Get("models", "best") == "fast" ? ModelVariant.Fast : ModelVariant.Best;
        string? dir = null;
        foreach (string language in args.Get("lang", "eng").Split('+'))
        {
            try
            {
                dir = store.EnsureAsync(language, variant).GetAwaiter().GetResult();
            }
            catch (Exception exception) when (exception is OcrException or IOException or System.Net.Http.HttpRequestException)
            {
                Fail("The model " + language + " could not be downloaded: " + exception.Message + " Give --tessdata DIR instead.");
            }
        }
        return dir!;
    }

    // Loads the model of --lang (default eng) from the tessdata folder.
    public static OcrModel LoadModel(SampleArgs args)
    {
        string dir = TessdataDir(args);
        try
        {
            return OcrModel.Load(dir, args.Get("lang", "eng"));
        }
        catch (OcrException exception)
        {
            Fail("The model could not be loaded from " + dir + ": " + exception.Message);
            throw;
        }
    }

    // The first positional argument, or a sample image.
    public static string InputImage(SampleArgs args, string defaultImage)
    {
        return args.Positional.Count > 0 ? RequireFile(args.Positional[0]) : ImageFile(defaultImage);
    }

    // The path of an existing file, or one clear line.
    public static string RequireFile(string path)
    {
        if (!File.Exists(path))
        {
            Fail("The file " + path + " does not exist.");
        }
        return path;
    }

    // One clear line and a non-zero exit code, no stack trace.
    public static void Fail(string message)
    {
        Console.Error.WriteLine(message);
        Environment.Exit(1);
    }
}
