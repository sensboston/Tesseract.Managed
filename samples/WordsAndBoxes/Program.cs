// WordsAndBoxes: print every word (or line, or symbol) with its confidence and bounding box.
// Usage: dotnet run --project samples/WordsAndBoxes -- [image] [--level word|line|symbol] [--tessdata DIR] [--lang eng]
using System;
using Samples;
using Tesseract;

var options = new SampleArgs(args);
string image = Sample.InputImage(options, "phototest.tif");
string level = options.Get("level", "word").ToLowerInvariant();
if (level != "word" && level != "line" && level != "symbol")
{
    Sample.Fail("--level must be word, line or symbol.");
}

using var engine = new OcrEngine(Sample.LoadModel(options));
OcrPage page = engine.Recognize(image);

static void Print(string text, float confidence, OcrRect box)
{
    Console.WriteLine($"{confidence,5:F1}  [{box.Left},{box.Top},{box.Right},{box.Bottom}]  {text}");
}

// The result is a plain tree: blocks, paragraphs, lines, words, symbols.
foreach (OcrBlock block in page.Blocks)
{
    foreach (OcrParagraph paragraph in block.Paragraphs)
    {
        foreach (OcrLine line in paragraph.Lines)
        {
            if (level == "line")
            {
                Print(line.Text, line.Confidence, line.Bounds);
                continue;
            }
            foreach (OcrWord word in line.Words)
            {
                if (level == "word")
                {
                    Print(word.Text, word.Confidence, word.Bounds);
                    continue;
                }
                foreach (OcrSymbol symbol in word.Symbols)
                {
                    Print(symbol.Text, symbol.Confidence, symbol.Bounds);
                }
            }
        }
    }
}
