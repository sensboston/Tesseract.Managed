// ToSearchablePdf: image(s) to ONE searchable PDF (each image is a page with an invisible text layer).
// The facade gives a PDF per page (OcrOptions.Outputs = Pdf), so for a many-page document this sample uses the layer 1
// API, the same way TessBaseApi.ProcessPages drives a renderer: BeginDocument, then per image SetImage + Recognize +
// AddImage, then EndDocument.
// Usage: dotnet run --project samples/ToSearchablePdf -- [image ...] [--out FILE.pdf] [--tessdata DIR] [--lang eng]
using System;
using System.Collections.Generic;
using System.IO;
using Leptonica;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
List<string> images = options.Positional.Count > 0 ? options.Positional : new() { Sample.ImageFile("phototest.tif") };
images.ForEach(image => Sample.RequireFile(image));
string pdfPath = options.Get("out") ?? Path.Combine(Sample.OutDir(new SampleArgs(Array.Empty<string>())), "document.pdf");
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pdfPath))!);

string tessdata = Sample.TessdataDir(options);
using var api = new TessBaseApi();
if (api.Init(TessModel.Load(tessdata, options.Get("lang", "eng"))) != 0)
{
    Sample.Fail("The engine could not be started with the models in " + tessdata + ".");
}

// The renderer collects the document in memory; false means "with the page image", not text only.
using var renderer = new TessPDFRenderer(tessdata, false);
renderer.BeginDocument("OCR");
foreach (string image in images)
{
    api.SetInputName(image);
    api.SetImage(Pix.Read(image));
    api.Recognize();
    renderer.AddImage(api);
    Console.WriteLine("Added " + image);
}
renderer.EndDocument();

File.WriteAllBytes(pdfPath, renderer.GetOutputBytes()!);
Console.WriteLine($"{images.Count} page(s) -> {pdfPath}");
