// Cancel: async recognition with a text progress bar and a timeout that cancels it.
// Usage: dotnet run --project samples/Cancel -- [image] [--timeout SECONDS] [--tessdata DIR] [--lang eng]
using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string image = options.Positional.Count > 0 ? Sample.RequireFile(options.Positional[0]) : Sample.ImageFile("p01_onecol_justified.png");
double seconds = double.Parse(options.Get("timeout", "8"), CultureInfo.InvariantCulture);

using var engine = new OcrEngine(Sample.LoadModel(options));

// The token is checked between words; the progress goes from 0 to 100.
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
var watch = Stopwatch.StartNew();
try
{
    OcrPage page = await engine.RecognizeAsync(image, new ProgressBar(), timeout.Token);
    Console.WriteLine($"\nDone in {watch.Elapsed.TotalSeconds:F1} s: {page.Text.Length} characters, confidence {page.MeanConfidence:F1}");
}
catch (OperationCanceledException)
{
    Console.WriteLine($"\nCancelled after {watch.Elapsed.TotalSeconds:F1} s (timeout {seconds} s); try --timeout 60 to let it finish.");
}

// An IProgress<int> that draws a bar on one console line (Progress<T> would post the reports to another thread).
sealed class ProgressBar : IProgress<int>
{
    public void Report(int percent)
    {
        int filled = percent * 30 / 100;
        Console.Write($"\r[{new string('#', filled)}{new string('.', 30 - filled)}] {percent,3}%");
    }
}
