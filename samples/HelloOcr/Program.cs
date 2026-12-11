// HelloOcr: recognize one image and print the text.
// Usage: dotnet run --project samples/HelloOcr -- [image] [--tessdata DIR] [--lang eng]
using System;
using System.Diagnostics;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string image = Sample.InputImage(options, "phototest.tif");

// Load the model once; it is immutable and can be shared by many engines.
var watch = Stopwatch.StartNew();
OcrModel model = Sample.LoadModel(options);
long loadMs = watch.ElapsedMilliseconds;

// One engine recognizes one image at a time.
using var engine = new OcrEngine(model);
OcrPage page = engine.Recognize(image);

long recognizeMs = watch.ElapsedMilliseconds - loadMs;

Console.WriteLine(page.Text);
Console.Error.WriteLine($"{page.Width}x{page.Height}, mean confidence {page.MeanConfidence:F1}");
Console.Error.WriteLine($"model load {loadMs} ms, recognize {recognizeMs} ms");
