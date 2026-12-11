// A small command line tool in the style of the tesseract CLI, built only on the public
// TessBaseApi. It is a sample and a test aid, not a full replacement of the upstream CLI:
//
//   tesseract-managed imagename outputbase|stdout [options] [txt] [tsv] [hocr] [alto] [page]
//
// Options: -l LANG[+LANG], --tessdata-dir PATH, --psm N, --oem N, --dpi N, -c VAR=VALUE.
// Output formats: txt (default), tsv, hocr, alto and page; PDF and the others come later.
// Not supported yet: multi-page images, image lists, configfiles other than txt and tsv,
// --list-langs and --print-parameters.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Leptonica;

namespace Tesseract.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            PrintUsage();
            return 1;
        }
        string image = args[0];
        string outputbase = args[1];
        string language = "eng";
        string? datapath = Environment.GetEnvironmentVariable("TESSDATA_PREFIX");
        int psm = -1;
        int oem = (int)OcrEngineMode.OEM_DEFAULT;
        int dpi = 0;
        var variables = new List<KeyValuePair<string, string>>();
        bool wantText = false;
        bool wantTsv = false;
        bool wantHocr = false;
        bool wantAlto = false;
        bool wantPage = false;
        for (int i = 2; i < args.Length; ++i)
        {
            string arg = args[i];
            if (arg == "-l" && i + 1 < args.Length)
            {
                language = args[++i];
            }
            else if (arg == "--tessdata-dir" && i + 1 < args.Length)
            {
                datapath = args[++i];
            }
            else if (arg == "--psm" && i + 1 < args.Length)
            {
                psm = int.Parse(args[++i], CultureInfo.InvariantCulture);
            }
            else if (arg == "--oem" && i + 1 < args.Length)
            {
                oem = int.Parse(args[++i], CultureInfo.InvariantCulture);
            }
            else if (arg == "--dpi" && i + 1 < args.Length)
            {
                dpi = int.Parse(args[++i], CultureInfo.InvariantCulture);
            }
            else if (arg == "-c" && i + 1 < args.Length)
            {
                string setting = args[++i];
                int eq = setting.IndexOf('=');
                if (eq <= 0)
                {
                    Console.Error.WriteLine("Missing = in configvar assignment: " + setting);
                    return 1;
                }
                variables.Add(new KeyValuePair<string, string>(setting.Substring(0, eq), setting.Substring(eq + 1)));
            }
            else if (arg == "txt")
            {
                wantText = true;
            }
            else if (arg == "tsv")
            {
                wantTsv = true;
            }
            else if (arg == "hocr")
            {
                wantHocr = true;
            }
            else if (arg == "alto")
            {
                wantAlto = true;
            }
            else if (arg == "page")
            {
                wantPage = true;
            }
            else
            {
                Console.Error.WriteLine("Unsupported argument: " + arg);
                PrintUsage();
                return 1;
            }
        }
        if (!wantText && !wantTsv && !wantHocr && !wantAlto && !wantPage)
        {
            wantText = true;
        }

        using var api = new TessBaseApi();
        if (api.Init(datapath, language, (OcrEngineMode)oem) != 0)
        {
            Console.Error.WriteLine("Could not initialize tesseract for language " + language + ".");
            return 1;
        }
        foreach (KeyValuePair<string, string> variable in variables)
        {
            if (!api.SetVariable(variable.Key, variable.Value))
            {
                Console.Error.WriteLine("Could not set option: " + variable.Key + "=" + variable.Value);
            }
        }
        if (psm >= 0)
        {
            api.SetPageSegMode((PageSegMode)psm);
        }
        else if (api.GetPageSegMode() == PageSegMode.PSM_SINGLE_BLOCK)
        {
            // Like the upstream CLI: the default is fully automatic page segmentation.
            api.SetPageSegMode(PageSegMode.PSM_AUTO);
        }

        Pix pix = Pix.Read(image);
        api.SetInputName(image);
        api.SetImage(pix);
        if (dpi > 0)
        {
            api.SetSourceResolution(dpi);
        }

        bool toStdout = outputbase == "-" || outputbase == "stdout";
        var renderers = new List<TessResultRenderer>();
        // The order of PreloadRenderers in the upstream CLI: hOCR, ALTO, PAGE, TSV, text.
        if (wantHocr)
        {
            renderers.Add(toStdout ? new TessHOcrRenderer(Console.OpenStandardOutput(), leaveOpen: true) : new TessHOcrRenderer(outputbase));
        }
        if (wantAlto)
        {
            renderers.Add(toStdout ? new TessAltoRenderer(Console.OpenStandardOutput(), leaveOpen: true) : new TessAltoRenderer(outputbase));
        }
        if (wantPage)
        {
            renderers.Add(toStdout ? new TessPAGERenderer(Console.OpenStandardOutput(), leaveOpen: true) : new TessPAGERenderer(outputbase));
        }
        if (wantTsv)
        {
            renderers.Add(toStdout ? new TessTsvRenderer(Console.OpenStandardOutput(), leaveOpen: true) : new TessTsvRenderer(outputbase));
        }
        if (wantText)
        {
            renderers.Add(toStdout ? new TessTextRenderer(Console.OpenStandardOutput(), leaveOpen: true) : new TessTextRenderer(outputbase));
        }
        TessResultRenderer first = renderers[0];
        for (int i = 1; i < renderers.Count; ++i)
        {
            first.Insert(renderers[i]);
        }
        if (api.Recognize() != 0)
        {
            Console.Error.WriteLine("Error during processing.");
            return 1;
        }
        bool ok = first.BeginDocument(Path.GetFileNameWithoutExtension(image)) && first.AddImage(api) && first.EndDocument();
        foreach (TessResultRenderer renderer in renderers)
        {
            renderer.Dispose();
        }
        return ok ? 0 : 1;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: tesseract-managed imagename outputbase|stdout [-l LANG] [--tessdata-dir PATH] [--psm N] [--oem N] [--dpi N] [-c VAR=VALUE] [txt] [tsv] [hocr] [alto] [page]");
        Console.Error.WriteLine("Version: " + TessBaseApi.Version());
    }
}
