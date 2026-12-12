using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Leptonica;
using OfficeIMO.DjVu;
using OfficeIMO.Drawing;

namespace Tesseract.Managed.Reader.Import;

/// <summary>
/// A DjVu document. The pages are decoded by OfficeIMO.DjVu, a managed decoder under the MIT license that needs no native
/// code. It is a young library: when it cannot read a file or a page, the DjVuLibre tool <c>ddjvu</c> is used instead if it
/// is on the PATH (the app never ships it). Without it the user gets a message that says where to get it.
/// </summary>
public sealed class DjvuSource : IPageSource
{
    private readonly string path_;
    private readonly DjVuDocument? document_;
    private readonly int pageCount_;
    private readonly string? ddjvu_;

    private DjvuSource(string path, DjVuDocument? document, int pageCount, string? ddjvu)
    {
        path_ = path;
        document_ = document;
        pageCount_ = pageCount;
        ddjvu_ = ddjvu;
        Name = Path.GetFileNameWithoutExtension(path);
    }

    public string Name { get; }

    public string Description => $"DjVu, {pageCount_} pages" + (document_ == null ? " (ddjvu)" : "");

    public int PageCount => pageCount_;

    /// <summary>Opens the file with the managed decoder, or with ddjvu if the managed decoder fails.</summary>
    public static DjvuSource Open(string path)
    {
        string? ddjvu = ExternalTool.Find("ddjvu");
        try
        {
            DjVuDocument document = DjVuDocument.Load(path, new DjVuLoadOptions());
            return new DjvuSource(path, document, document.Pages.Count, ddjvu);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The managed decoder does not know this file. DjVuLibre may.
            if (ddjvu != null)
            {
                int count = CountPagesWithDjvused(path);
                if (count > 0)
                {
                    return new DjvuSource(path, null, count, ddjvu);
                }
            }
            throw new ImportException(
                $"Cannot read the DjVu file {Path.GetFileName(path)}: {e.Message}\n\n" +
                "The built-in decoder could not open it. You can install DjVuLibre (https://djvu.sourceforge.net/) " +
                "and put its tools ddjvu and djvused on the PATH; the app will use them for such files.", e);
        }
    }

    public Pix GetPage(int index)
    {
        if (document_ != null)
        {
            try
            {
                return RenderManaged(document_.Pages[index]);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (ddjvu_ == null)
                {
                    throw new ImportException(
                        $"Cannot decode page {index + 1} of the DjVu file: {e.Message}\n" +
                        "Install DjVuLibre and put ddjvu on the PATH to try its decoder.", e);
                }
            }
        }
        return RenderWithDdjvu(index);
    }

    public void Dispose()
    {
    }

    private static Pix RenderManaged(DjVuPage page)
    {
        int dpi = page.Dpi > 0 ? page.Dpi : 300;
        DjVuRenderResult result = page.Render(new DjVuRenderOptions { Dpi = dpi });
        OfficeRasterImage image = result.Image;
        byte[] rgba = image.GetPixels();
        Pix pix = Pix.Create(image.Width, image.Height, 32);
        uint[] data = pix.Data;
        int wpl = pix.Wpl;
        for (int y = 0; y < image.Height; y++)
        {
            int src = y * image.Width * 4;
            int dst = y * wpl;
            for (int x = 0; x < image.Width; x++, src += 4)
            {
                // A Leptonica RGB pixel is the word 0xRRGGBBAA.
                data[dst + x] = ((uint)rgba[src] << 24) | ((uint)rgba[src + 1] << 16) | ((uint)rgba[src + 2] << 8) | 0xFFu;
            }
        }
        pix.XRes = dpi;
        pix.YRes = dpi;
        return pix;
    }

    private Pix RenderWithDdjvu(int index)
    {
        string temp = Path.Combine(Path.GetTempPath(), "tesseract-reader-" + Guid.NewGuid().ToString("N") + ".ppm");
        try
        {
            ExternalTool.Run(ddjvu_!, $"-format=ppm -page={index + 1} \"{path_}\" \"{temp}\"");
            return Pix.Read(temp);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
                // A temporary file that stays is harmless.
            }
        }
    }

    private static int CountPagesWithDjvused(string path)
    {
        string? djvused = ExternalTool.Find("djvused");
        if (djvused == null)
        {
            return 0;
        }
        string output = ExternalTool.Run(djvused, $"-e n \"{path}\"");
        return int.TryParse(output.Trim(), out int n) ? n : 0;
    }
}

/// <summary>Finds and runs a command line tool that the user installed.</summary>
public static class ExternalTool
{
    /// <summary>The full path of a tool found on the PATH, or null.</summary>
    public static string? Find(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        // A page in the browser cannot start programs.
        if (path == null || OperatingSystem.IsBrowser())
        {
            return null;
        }
        string[] names = OperatingSystem.IsWindows() ? new[] { name + ".exe", name + ".cmd", name } : new[] { name };
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string n in names)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim('"'), n);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch (ArgumentException)
                {
                    // A damaged entry of the PATH.
                }
            }
        }
        return null;
    }

    /// <summary>Runs a tool and returns what it wrote to the standard output; throws ImportException if it fails.</summary>
    public static string Run(string tool, string arguments)
    {
        var info = new ProcessStartInfo(tool, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(info) ?? throw new ImportException($"Cannot start {tool}.");
        string error = "";
        var errorReader = new Thread(() => error = process.StandardError.ReadToEnd());
        errorReader.Start();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        errorReader.Join();
        if (process.ExitCode != 0)
        {
            throw new ImportException($"{Path.GetFileName(tool)} failed: {error.Trim()}");
        }
        return output;
    }
}
