// BatchFolder: recognize the images of a folder in parallel with an OcrEnginePool, one .txt file per image.
// The project file turns on Server GC and turns off concurrent GC (see BatchFolder.csproj); the pool recommends this
// setting for throughput in a batch job or a server. It ends up in BatchFolder.runtimeconfig.json.
// Usage: dotnet run --project samples/BatchFolder -- [folder] [--max N] [--threads N] [--out DIR] [--tessdata DIR] [--lang eng]
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string folder = options.Positional.Count > 0 ? options.Positional[0] : Sample.ImageFolder();
string outDir = Sample.OutDir(options);
int max = int.Parse(options.Get("max", "8"));
int threads = int.Parse(options.Get("threads", "0"));

string[] extensions = { ".png", ".tif", ".tiff", ".jpg", ".jpeg" };
string[] files = Directory.EnumerateFiles(folder)
    .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
    .OrderBy(f => f, StringComparer.Ordinal).Take(max).ToArray();
if (files.Length == 0)
{
    Sample.Fail("No images in " + folder);
}

// The pool makes engines on demand, up to the limit; 0 means one per core. The model is shared.
using var pool = new OcrEnginePool(Sample.LoadModel(options), null, threads);
Console.WriteLine($"{files.Length} images, up to {pool.MaxDegreeOfParallelism} at a time, server GC: {GCSettings.IsServerGC}");

var watch = Stopwatch.StartNew();
int done = 0;

// Pages come back in the order of the files; pass preserveOrder: false to get each one as soon as it is ready.
await foreach (OcrPage page in pool.RecognizeManyAsync(files))
{
    string file = files[done++];
    File.WriteAllText(Path.Combine(outDir, Path.GetFileNameWithoutExtension(file) + ".txt"), page.Text);
    Console.WriteLine($"[{done}/{files.Length}] {Path.GetFileName(file)}: {page.Text.Length} chars, confidence {page.MeanConfidence:F1}, {watch.Elapsed.TotalSeconds:F1} s");
}

watch.Stop();
Console.WriteLine($"Done: {files.Length} images in {watch.Elapsed.TotalSeconds:F1} s ({watch.Elapsed.TotalSeconds / files.Length:F2} s per image). Texts are in {outDir}");
