// A sample of the .NET facade: recognize one image file, print the text, then every word with its confidence and box.
//
//   tesseract-facade-console IMAGE [--tessdata DIR] [--lang eng] [--psm N]
//
// The tessdata directory defaults to the environment variable TESSDATA_PREFIX.
using System;
using System.Globalization;
using Tesseract;
using Tesseract.CCMain;

namespace Tesseract.Samples.FacadeConsole;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: tesseract-facade-console IMAGE [--tessdata DIR] [--lang eng] [--psm N]");
            return 1;
        }
        string image = args[0];
        string? tessdata = Environment.GetEnvironmentVariable("TESSDATA_PREFIX");
        string language = "eng";
        PageSegMode psm = PageSegMode.PSM_AUTO;
        for (int i = 1; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--tessdata":
                    tessdata = args[i + 1];
                    break;
                case "--lang":
                    language = args[i + 1];
                    break;
                case "--psm":
                    psm = (PageSegMode)int.Parse(args[i + 1], CultureInfo.InvariantCulture);
                    break;
                default:
                    Console.Error.WriteLine("unknown option " + args[i]);
                    return 1;
            }
        }
        if (string.IsNullOrEmpty(tessdata))
        {
            Console.Error.WriteLine("give --tessdata DIR or set TESSDATA_PREFIX");
            return 1;
        }

        try
        {
            // Once: the model. Then an engine (or a pool of engines for many pages).
            OcrModel model = OcrModel.Load(tessdata, language);
            using var engine = new OcrEngine(model, new OcrOptions { PageSegMode = psm });
            OcrPage page = engine.Recognize(image);

            Console.WriteLine(page.Text);
            Console.WriteLine("--- {0}x{1} pixels, mean confidence {2:F1}", page.Width, page.Height,
                              page.MeanConfidence);
            foreach (OcrBlock block in page.Blocks)
            {
                foreach (OcrParagraph paragraph in block.Paragraphs)
                {
                    foreach (OcrLine line in paragraph.Lines)
                    {
                        foreach (OcrWord word in line.Words)
                        {
                            Console.WriteLine("{0,5:F1}  [{1},{2},{3},{4}]  {5}", word.Confidence, word.Bounds.Left,
                                              word.Bounds.Top, word.Bounds.Width, word.Bounds.Height, word.Text);
                        }
                    }
                }
            }
            return 0;
        }
        catch (OcrException exception)
        {
            Console.Error.WriteLine("error: " + exception.Message);
            return 2;
        }
    }
}
