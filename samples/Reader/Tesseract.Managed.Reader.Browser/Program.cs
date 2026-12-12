// Tesseract.Managed Reader in the browser. The views are the ones of the desktop app (Tesseract.Managed.Reader.App); this
// head only does what a browser needs: the settings in the local storage of the page, the models from the site, and the
// start of Avalonia in the page. Everything runs in the browser of the user: the site only serves files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Threading;
using Leptonica;
using Tesseract.Managed.Reader.Remote;
using Tesseract.Managed.Reader.Settings;

[assembly: SupportedOSPlatform("browser")]

namespace Tesseract.Managed.Reader.Browser;

internal static partial class Program
{
    // The languages whose models the site has, fast ones loaded at start, best ones when chosen.
    private static readonly string[] Languages = { "eng", "rus", "spa" };

    private const string SettingsKey = "tesseract-reader-settings";

    private static async Task Main(string[] args)
    {
        // There is no GPU for Leptonica.Managed here.
        LeptGpu.Mode = GpuMode.CpuOnly;
        AppSettings.TextStore = (() => GetItem(SettingsKey), json => SetItem(SettingsKey, json));

        // The fast models go where the desktop app has its models: tessdata/fast next to the program (here: in the memory file
        // system of the page). Then the settings and the views find them the same way.
        Uri site = new(PageUrl());
        await FetchAsync(site, "fast", Report);
        App.FetchModels = (best, report) => FetchAsync(site, best ? "best" : "fast", report);

        // The site may also have the recognition server (Tesseract.Managed.Reader.Server behind /api/): much faster than the
        // browser. Without it, or when the user turns it off in Settings, the pages are recognized here.
        var server = new RemoteOcrClient(site);
        if (await server.IsAvailableAsync())
        {
            App.RemoteOcr = server;
        }

        // ?open=<address of a file on the site>: opens it at start (a sample book, and the automatic check of the page).
        string? open = OpenParameter(site);
        if (open != null)
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetFileName(new Uri(open).LocalPath));
            using var http = new HttpClient();
            await File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(open));
            App.Options = new StartupOptions { Paths = { path } };
        }

        // With .NET threads the dispatcher of Avalonia (12.1) runs on a web worker and, idle, does not wake up for the clicks
        // and keys on its own: they wait until some other work comes. A timer on the UI thread keeps it awake.
        App.ViewStarted = () => new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, static (_, _) => { }).Start();
        RemoveLoading();
        await AppBuilder.Configure<App>().WithInterFont().StartBrowserAppAsync("out");
    }

    // Downloads models/<kind>/<lang>.traineddata of the site into tessdata/<kind>, the ones that are not there yet. The browser
    // keeps them in its cache, so a second visit loads them from the disk.
    private static async Task FetchAsync(Uri site, string kind, Action<string> report)
    {
        string dir = Path.Combine(AppSettings.BundledModels, kind);
        Directory.CreateDirectory(dir);
        using var http = new HttpClient();
        var missing = new List<string>();
        foreach (string language in Languages)
        {
            if (!File.Exists(Path.Combine(dir, language + ".traineddata")))
            {
                missing.Add(language);
            }
        }
        for (int i = 0; i < missing.Count; i++)
        {
            report($"Loading the {kind} models ({i + 1} of {missing.Count})...");
            byte[] data = await http.GetByteArrayAsync(new Uri(site, $"models/{kind}/{missing[i]}.traineddata"));
            await File.WriteAllBytesAsync(Path.Combine(dir, missing[i] + ".traineddata"), data);
        }
        if (missing.Count > 0)
        {
            report("");
        }
    }

    private static string? OpenParameter(Uri site)
    {
        foreach (string part in site.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("open=", StringComparison.Ordinal))
            {
                return new Uri(site, Uri.UnescapeDataString(part.Substring(5))).ToString();
            }
        }
        return null;
    }

    // Progress before the views are on the page: the text of the loading message in index.html.
    private static void Report(string text) => SetLoadingText(text);

    [JSImport("globalThis.localStorage.getItem")]
    private static partial string? GetItem(string key);

    [JSImport("globalThis.localStorage.setItem")]
    private static partial void SetItem(string key, string value);

    [JSImport("globalThis.readerPageUrl")]
    private static partial string PageUrl();

    [JSImport("globalThis.readerRemoveLoading")]
    private static partial void RemoveLoading();

    [JSImport("globalThis.readerLoadingText")]
    private static partial void SetLoadingText(string text);
}
