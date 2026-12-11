// ToHocrTsvAlto: one image to .hocr, .tsv, .alto.xml and .page.xml files side by side.
// Usage: dotnet run --project samples/ToHocrTsvAlto -- [image] [--out DIR] [--tessdata DIR] [--lang eng]
using System;
using System.IO;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string image = Sample.InputImage(options, "phototest.tif");
string stem = Path.Combine(Sample.OutDir(options), Path.GetFileNameWithoutExtension(image));

// One recognition makes all four formats.
var ocrOptions = new OcrOptions { Outputs = OcrOutputs.Hocr | OcrOutputs.Tsv | OcrOutputs.Alto | OcrOutputs.Page };
using var engine = new OcrEngine(Sample.LoadModel(options), ocrOptions);
OcrPage page = engine.Recognize(image);

static void Save(string path, string? content)
{
    File.WriteAllText(path, content ?? string.Empty);
    Console.WriteLine($"{path}  {new FileInfo(path).Length} bytes");
}

Save(stem + ".hocr", page.Hocr);
Save(stem + ".tsv", page.Tsv);
Save(stem + ".alto.xml", page.Alto);
Save(stem + ".page.xml", page.PageXml);
