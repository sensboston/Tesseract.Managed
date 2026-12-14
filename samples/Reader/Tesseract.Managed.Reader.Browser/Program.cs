// Tesseract.Managed Reader in the browser. The views are the ones of the desktop app (Tesseract.Managed.Reader.App); this
// head only does what a browser needs: the settings in the local storage of the page, the models from the site, and the
// start of Avalonia in the page. Everything runs in the browser of the user: the site only serves files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Browser;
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

    // The book last opened from the server of the site: its id and file name.
    private const string BookKey = "tesseract-reader-book";

    private static async Task Main(string[] args)
    {
        // There is no GPU for Leptonica.Managed here.
        LeptGpu.Mode = GpuMode.CpuOnly;
        AppSettings.TextStore = (() => GetItem(SettingsKey), json => SetItem(SettingsKey, json));

        // The fast models go where the desktop app has its models: tessdata/fast next to the program (here: in the memory file
        // system of the page). Then the settings and the views find them the same way: they tell which languages there are.
        Uri site = new(PageUrl());
        await FetchAsync(site, "fast", Report);

        // The pages are recognized by the server of the site (Tesseract.Managed.Reader.Server behind /api/). .NET in the page
        // has one thread: a page recognized here would keep the views from the clicks for many seconds.
        App.KeepAwake = KeepAwake;
        App.RememberBook = (id, name) => SetItem(BookKey, id + "|" + name);
        // The swipes come from the touch events of the browser (main.js); the app turns the page.
        App.TouchSwipes = true;
        OnSwipe(direction => App.Swiped?.Invoke(direction));
        App.HashFile = async path => await Sha256(new ArraySegment<byte>(await File.ReadAllBytesAsync(path)));
        var server = new RemoteOcrClient(site);
        if (await server.IsAvailableAsync())
        {
            App.RemoteOcr = server;
        }

        // ?open=<address of a file on the site>: opens it at start (a sample book, and the automatic check of the page);
        // &recognize also recognizes it, like --recognize of the desktop app.
        string? open = OpenParameter(site);
        if (open != null)
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetFileName(new Uri(open).LocalPath));
            using var http = new HttpClient();
            await File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(open));
            bool recognize = site.Query.TrimStart('?').Split('&').Contains("recognize");
            App.Options = StartupOptions.Parse(recognize ? new[] { path, "--recognize" } : new[] { path });
        }
        // The page started again after the browser took its graphics away (main.js): the book that was open comes back from
        // the server, which has its file and its pages.
        else if (TakeResume() && App.RemoteOcr != null && GetItem(BookKey) is string last && last.Split('|', 2) is [var id, var name])
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), Path.GetFileName(name));
                using var http = new HttpClient();
                await File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(new Uri(site, $"api/books/{id}/file")));
                App.Options = StartupOptions.Parse(new[] { path });
            }
            catch (HttpRequestException)
            {
                // The server does not have it any more: the page starts empty.
            }
        }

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

    // The bytes are only valid during the call: the script copies them before it waits for the digest.
    [JSImport("globalThis.readerSha256")]
    private static partial Task<string> Sha256([JSMarshalAs<JSType.MemoryView>] ArraySegment<byte> data);

    [JSImport("globalThis.readerOnSwipe")]
    private static partial void OnSwipe([JSMarshalAs<JSType.Function<JSType.Number>>] Action<int> handler);

    [JSImport("globalThis.readerTakeResume")]
    private static partial bool TakeResume();

    [JSImport("globalThis.readerKeepAwake")]
    private static partial void KeepAwake(bool on);

    [JSImport("globalThis.readerRemoveLoading")]
    private static partial void RemoveLoading();

    [JSImport("globalThis.readerLoadingText")]
    private static partial void SetLoadingText(string text);
}
