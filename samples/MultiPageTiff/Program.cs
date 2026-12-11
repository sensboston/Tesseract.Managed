// MultiPageTiff: recognize a multi-page TIFF and print the text of every page.
// Without an argument the sample first makes a 3-page TIFF from the sample images in the output folder.
// Usage: dotnet run --project samples/MultiPageTiff -- [file.tif] [--out DIR] [--tessdata DIR] [--lang eng]
using System;
using System.IO;
using Leptonica;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string tiff;
if (options.Positional.Count > 0)
{
    tiff = Sample.RequireFile(options.Positional[0]);
}
else
{
    // Append three single page images to one file ("w" starts the file, "a" adds a page).
    tiff = Path.Combine(Sample.OutDir(options), "sample-multipage.tif");
    string[] pages = { "phototest.tif", "eurotext.tif", "segmodeimg.tif" };
    for (int i = 0; i < pages.Length; i++)
    {
        Pix.WriteTiff(tiff, Pix.Read(Sample.ImageFile(pages[i])), L.IFF_TIFF_ZIP, i == 0 ? "w" : "a");
    }
    Console.WriteLine("Made " + tiff);
}

using var engine = new OcrEngine(Sample.LoadModel(options));

// The pages arrive one by one, as soon as each is recognized.
int number = 0;
await foreach (OcrPage page in engine.RecognizePagesAsync(tiff))
{
    number++;
    string text = page.Text.Trim();
    Console.WriteLine($"--- page {number}: {page.Width}x{page.Height}, confidence {page.MeanConfidence:F1} ---");
    Console.WriteLine(text.Length > 200 ? text[..200] + "..." : text);
}
