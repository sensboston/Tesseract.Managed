// The recognition server of the Reader in the browser (freeocr.app). The page in the browser stays the user interface: it opens
// the book, shows it, builds and exports it. Only the page images come here, as greyscale JPEG, and the recognized pages go
// back as JSON, made by the same engine with the same options as the desktop Reader.
//
//   GET  /api/health                                   200 when the server runs
//   POST /api/ocr?lang=rus+eng&best=1&pdf=0            body: the page image; answer: the OcrPage
//   POST /api/detect?candidates=eng+rus+spa&best=1     form: the page images ("pages"); answer: the LanguageDetectionResult
// Without best the best models are used (best=0 for the fast ones).
//
// The books (see BookStore): the page sends the whole file once, and the server recognizes it to the end, also when the page
// is closed. The id of a book is the SHA-256 of the file, so opening the same file again finds it.
//   GET  /api/books/ID                       answer: the ServerBook, or 404
//   GET  /api/books/ID/upload                answer: {"length": the bytes of the file that have come}
//   PUT  /api/books/ID/upload?offset=N       body: the next part of the file (a few MB; 200 MB in all at most)
//   POST /api/books/ID/upload/done?name=book.pdf   the file is all there; answer: the ServerBook
//   POST /api/books/ID/recognize             body: the ServerRecognition; answer: the ServerBook
//   POST /api/books/ID/stop                  answer: the ServerBook
//   GET  /api/books/ID/pages?list=0,1,2      answer: {"0": OcrPage, ...} for the recognized ones among them (50 at most)
//   POST /api/books/ID/export                body: the ServerExport (format, title); answer: the ServerExportState
//   GET  /api/books/ID/export                answer: the ServerExportState (pages built so far, ready, error)
//   GET  /api/books/ID/export/file           the exported file
//   GET  /api/books/ID/file                  the file of the book (a page that had to start again opens it again)
// The books are kept in a folder ("Books" in the configuration, --Books DIR) that the web server does not serve, and no page
// links to them: only who has the file can ask for its book.
//
// The models are a tessdata folder with fast/ and best/ in it, like next to the desktop Reader ("Models" in the configuration,
// --Models DIR). The pages are recognized one per processor at a time; the others wait in a short queue, and when it is full the
// server answers 503, so that a crowd cannot take the machine down. Listens on 127.0.0.1:5080 (nginx in front).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tesseract;
using Tesseract.Managed.Reader.Document;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
string models = builder.Configuration["Models"] ?? Path.Combine(AppContext.BaseDirectory, "tessdata");
int workers = Math.Max(1, builder.Configuration.GetValue("Workers", Environment.ProcessorCount));
int maxWaiting = builder.Configuration.GetValue("MaxWaiting", 12);
string books = builder.Configuration["Books"] ?? Path.Combine(AppContext.BaseDirectory, "books");

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(builder.Configuration.GetValue("Port", 5080));
    // A scanned page as JPEG is a few hundred kilobytes; this leaves room for big ones.
    options.Limits.MaxRequestBodySize = 30 * 1024 * 1024;
});
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.IncludeFields = true;
});
LeptGpu.Mode = GpuMode.CpuOnly;
// The builder of an export keeps every pool thread busy for a while: the pool starts with enough threads that the requests
// are still answered meanwhile (on two cores it would add them slowly, and the page saw the server go silent).
ThreadPool.GetMinThreads(out int minWorkers, out int minIo);
ThreadPool.SetMinThreads(Math.Max(minWorkers, 32), minIo);

var service = new RecognitionService(models, workers, maxWaiting);
WebApplication app = builder.Build();
JsonSerializerOptions json = app.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
var store = new BookStore(books, service, json, workers);

// Nothing here is for search engines.
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    await next();
});

app.MapGet("/api/health", () => Results.Ok(new { ok = true, workers }));

app.MapPost("/api/ocr", async (HttpRequest request, string lang, int? best, int? pdf, CancellationToken token) =>
{
    using var body = new MemoryStream();
    await request.Body.CopyToAsync(body, token);
    return await service.RunAsync(() => service.Recognize(body.ToArray(), lang, best != 0, pdf == 1), token);
});

app.MapPost("/api/detect", async (HttpRequest request, string candidates, int? best, CancellationToken token) =>
{
    IFormCollection form = await request.ReadFormAsync(token);
    var images = new List<byte[]>();
    foreach (IFormFile file in form.Files.Take(8))
    {
        using var data = new MemoryStream();
        await file.CopyToAsync(data, token);
        images.Add(data.ToArray());
    }
    return await service.RunAsync(() => service.Detect(images, candidates, best != 0), token);
});

app.MapGet("/api/books/{id}", (string id) =>
    BookStore.IsId(id) && store.Get(id) is { } book ? Results.Ok(book) : Results.NotFound());

app.MapGet("/api/books/{id}/upload", (string id) =>
    BookStore.IsId(id) ? Results.Ok(new ServerUpload { Length = store.Uploaded(id) }) : Results.NotFound());

app.MapPut("/api/books/{id}/upload", async (HttpContext context, string id, long offset, CancellationToken token) =>
{
    if (!BookStore.IsId(id))
    {
        return Results.NotFound();
    }
    try
    {
        return Results.Ok(new ServerUpload { Length = await store.AppendAsync(id, offset, context.Request.Body, token) });
    }
    catch (ArgumentException e)
    {
        return Results.Json(new { error = e.Message, length = store.Uploaded(id) }, statusCode: StatusCodes.Status409Conflict);
    }
});

app.MapPost("/api/books/{id}/upload/done", (string id, string name) =>
{
    if (!BookStore.IsId(id))
    {
        return Results.NotFound();
    }
    try
    {
        return Results.Ok(store.Finish(id, name));
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

app.MapPost("/api/books/{id}/recognize", async (HttpContext context, string id, ServerRecognition request) =>
{
    try
    {
        return BookStore.IsId(id) && await store.RecognizeAsync(id, request, Owner(context)) is { } book ? Results.Ok(book) : Results.NotFound();
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
    catch (InvalidOperationException e)
    {
        return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status429TooManyRequests);
    }
});

app.MapPost("/api/books/{id}/stop", (string id) =>
    BookStore.IsId(id) && store.Stop(id) is { } book ? Results.Ok(book) : Results.NotFound());

app.MapPost("/api/books/{id}/export", (string id, ServerExport request) =>
{
    try
    {
        return BookStore.IsId(id) && store.StartExport(id, request) is { } state ? Results.Ok(state) : Results.NotFound();
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(new { error = e.Message });
    }
});

app.MapGet("/api/books/{id}/export", (string id) =>
    BookStore.IsId(id) && store.ExportState(id) is { } state ? Results.Ok(state) : Results.NotFound());

app.MapGet("/api/books/{id}/file", (string id) =>
    BookStore.IsId(id) && store.BookFile(id) is { } file ? Results.File(file, "application/octet-stream") : Results.NotFound());

app.MapGet("/api/books/{id}/export/file", (string id) =>
    BookStore.IsId(id) && store.ExportFile(id) is { } file ? Results.File(file, "application/octet-stream") : Results.NotFound());

app.MapGet("/api/books/{id}/pages", (string id, string list) =>
{
    if (!BookStore.IsId(id))
    {
        return Results.NotFound();
    }
    IEnumerable<int> pages = list.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                 .Select(p => int.TryParse(p, out int n) ? n : -1).Where(n => n >= 0);
    return Results.Text(store.Pages(id, pages), "application/json");
});

app.Run();

// The address of the visitor: Cloudflare and nginx are in front and pass it on.
static string Owner(HttpContext context)
{
    string? address = context.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
                      ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim();
    return address ?? context.Connection.RemoteIpAddress?.ToString() ?? "";
}

/// <summary>The models, the engines and the queue.</summary>
internal sealed class RecognitionService(string models, int workers, int maxWaiting)
{
    private readonly SemaphoreSlim slots_ = new(workers);
    private int waiting_;

    // One model per set of languages and kind, loaded on first use and kept: a few hundred megabytes at most for the three
    // languages of the site.
    private readonly ConcurrentDictionary<(string Languages, bool Best), Lazy<OcrModel>> models_ = new();

    // The engines of the enhanced mode, with and without the searchable PDF, per model.
    private readonly ConcurrentDictionary<(string Languages, bool Best, bool Pdf), OcrEnginePool> pools_ = new();

    /// <summary>Runs a job in one of the slots, or answers 503 when too many are waiting already.</summary>
    public async Task<IResult> RunAsync<T>(Func<T> job, CancellationToken token)
    {
        if (Interlocked.Increment(ref waiting_) > workers + maxWaiting)
        {
            Interlocked.Decrement(ref waiting_);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        try
        {
            await slots_.WaitAsync(token);
            try
            {
                return Results.Ok(await Task.Run(job, token));
            }
            finally
            {
                slots_.Release();
            }
        }
        catch (Exception e) when (e is OcrException or ArgumentException or InvalidOperationException or IOException)
        {
            return Results.BadRequest(new { error = e.Message });
        }
        finally
        {
            Interlocked.Decrement(ref waiting_);
        }
    }

    public OcrPage Recognize(byte[] image, string languages, bool best, bool pdf)
    {
        OcrEnginePool pool = Pool(languages, best, pdf);
        Pix pix = Pix.ReadMem(image);
        OcrPage page = pool.RecognizeAsync(pix, null, CancellationToken.None).GetAwaiter().GetResult();
        // The big lone characters (a chapter number) that the layout misses; the Reader uses no symbols, and without them the
        // answer is a few times shorter.
        return PageResults.WithoutSymbols(LoneGlyphs.Add(page, pix, Model(Check(languages), best)));
    }

    /// <summary>The engines for the languages and the kind of models, made on first use.</summary>
    public OcrEnginePool Pool(string languages, bool best, bool pdf)
    {
        string key = Check(languages);
        return pools_.GetOrAdd((key, best, pdf), k =>
        {
            var options = OcrOptions.Enhanced with { Outputs = k.Pdf ? OcrOutputs.Text | OcrOutputs.Pdf : OcrOutputs.Text };
            // The slots limit the pages in work; each pool may use them all.
            return new OcrEnginePool(Model(k.Languages, k.Best), options, workers);
        });
    }

    /// <summary>Recognizes a page of a book in one of the slots, like the pages of /api/ocr (which wait no longer than these).</summary>
    public async Task<OcrPage> RecognizeAsync(OcrEnginePool pool, string languages, bool best, Func<Pix> page)
    {
        await slots_.WaitAsync();
        try
        {
            return await Task.Run(async () =>
            {
                Pix image = page();
                OcrPage result = await pool.RecognizeAsync(image);
                return PageResults.WithoutSymbols(LoneGlyphs.Add(result, image, Model(Check(languages), best)));
            });
        }
        finally
        {
            slots_.Release();
        }
    }

    /// <summary>Throws <see cref="ArgumentException"/> unless the languages are installed (three at most, or max).</summary>
    public void CheckLanguages(string languages, int max = 3) => Check(languages, max);

    public LanguageDetectionResult Detect(IReadOnlyList<byte[]> images, string candidates, bool best)
    {
        var pages = images.Select(i => Pix.ReadMem(i)).ToList();
        return Detect(pages, candidates.Split('+', StringSplitOptions.RemoveEmptyEntries), best);
    }

    /// <summary>Detects the languages of the pages among the candidates.</summary>
    public LanguageDetectionResult Detect(IReadOnlyList<Pix> pages, IReadOnlyCollection<string> candidates, bool best)
    {
        return new LanguageDetector(Folder(best)).Detect(pages, candidates);
    }

    /// <summary>Runs a job in one of the slots (waiting as long as it takes), on the thread pool.</summary>
    public async Task<T> InSlotAsync<T>(Func<T> job)
    {
        await slots_.WaitAsync();
        try
        {
            return await Task.Run(job);
        }
        finally
        {
            slots_.Release();
        }
    }

    private OcrModel Model(string languages, bool best)
    {
        return models_.GetOrAdd((languages, best), k => new Lazy<OcrModel>(() => OcrModel.Load(Folder(k.Best), k.Languages.Split('+'))))
                      .Value;
    }

    // The folder of the kind of models; the fast ones when there are no best ones.
    private string Folder(bool best)
    {
        string wanted = Path.Combine(models, best ? "best" : "fast");
        return Directory.Exists(wanted) ? wanted : Path.Combine(models, "fast");
    }

    // Only installed languages, at most three: the languages come from the query string of anybody.
    private string Check(string languages, int max = 3)
    {
        string[] codes = languages.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (codes.Length == 0 || codes.Length > max ||
            codes.Any(c => c.Any(ch => !char.IsAsciiLetterLower(ch) && ch != '_') || !File.Exists(Path.Combine(Folder(false), c + ".traineddata"))))
        {
            throw new ArgumentException("Unknown languages: " + languages);
        }
        return string.Join("+", codes);
    }
}
