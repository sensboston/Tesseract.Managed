// Region: recognize only a rectangle of a page (OcrOptions.Region), then a single text line (PSM_SINGLE_LINE).
// Usage: dotnet run --project samples/Region -- [image] [--region left,top,width,height] [--line-image image] [--tessdata DIR] [--lang eng]
using System;
using Samples;
using Tesseract;
using Tesseract.CCMain;

var options = new SampleArgs(args);
string image = Sample.InputImage(options, "phototest.tif");
string lineImage = options.Get("line-image") is string given ? Sample.RequireFile(given) : Sample.ImageFile("HelloGoogle.tif");
OcrModel model = Sample.LoadModel(options);

// 1. A rectangle: the engine looks at this part of the image only. Pixels from the top left corner.
string[] parts = options.Get("region", "30,85,600,100").Split(',', StringSplitOptions.TrimEntries);
if (parts.Length != 4)
{
    Sample.Fail("--region needs left,top,width,height");
}
int[] r = Array.ConvertAll(parts, int.Parse);
var regionOptions = new OcrOptions { Region = new OcrRect(r[0], r[1], r[2], r[3]) };
using (var engine = new OcrEngine(model, regionOptions))
{
    OcrPage page = engine.Recognize(image);
    Console.WriteLine($"--- region {r[0]},{r[1]} {r[2]}x{r[3]} of {image} ---");
    Console.WriteLine(page.Text.Trim());
}

// 2. An image that is known to hold one line: skip the layout analysis.
var lineOptions = new OcrOptions { PageSegMode = PageSegMode.PSM_SINGLE_LINE };
using (var engine = new OcrEngine(model, lineOptions))
{
    OcrPage page = engine.Recognize(lineImage);
    Console.WriteLine($"--- single line {lineImage} ---");
    Console.WriteLine($"{page.Text.Trim()}   (confidence {page.MeanConfidence:F1})");
}
