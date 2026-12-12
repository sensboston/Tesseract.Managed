// The recognition server of the Reader in the browser (freeocr.app). The page in the browser stays the user interface: it opens
// the book, shows it, builds and exports it. Only the page images come here, as greyscale JPEG, and the recognized pages go
// back as JSON, made by the same engine with the same options as the desktop Reader.
//
//   GET  /api/health                                   200 when the server runs
//   POST /api/ocr?lang=rus+eng&best=1&pdf=0            body: the page image; answer: the OcrPage
//   POST /api/detect?candidates=eng+rus+spa&best=1     form: the page images ("pages"); answer: the LanguageDetectionResult
// Without best the best models are used (best=0 for the fast ones).
//
// The models are a tessdata folder with fast/ and best/ in it, like next to the desktop Reader ("Models" in the configuration,
// --Models DIR). The pages are recognized one per processor at a time; the others wait in a short queue, and when it is full the
// server answers 503, so that a crowd cannot take the machine down. Listens on 127.0.0.1:5080 (nginx in front).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tesseract;
using Tesseract.Managed.Reader.Document;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
string models = builder.Configuration["Models"] ?? Path.Combine(AppContext.BaseDirectory, "tessdata");
int workers = Math.Max(1, builder.Configuration.GetValue("Workers", Environment.ProcessorCount));
int maxWaiting = builder.Configuration.GetValue("MaxWaiting", 12);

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

var service = new RecognitionService(models, workers, maxWaiting);
WebApplication app = builder.Build();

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

app.Run();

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
        string key = Check(languages);
        OcrEnginePool pool = pools_.GetOrAdd((key, best, pdf), k =>
        {
            var options = OcrOptions.Enhanced with { Outputs = k.Pdf ? OcrOutputs.Text | OcrOutputs.Pdf : OcrOutputs.Text };
            // The slots limit the pages in work; each pool may use them all.
            return new OcrEnginePool(Model(k.Languages, k.Best), options, workers);
        });
        // The Reader uses no symbols; without them the answer is a few times shorter.
        OcrPage page = pool.RecognizeAsync(new MemoryStream(image), null, CancellationToken.None).GetAwaiter().GetResult();
        return PageResults.WithoutSymbols(page);
    }

    public LanguageDetectionResult Detect(IReadOnlyList<byte[]> images, string candidates, bool best)
    {
        string folder = Folder(best);
        var pages = images.Select(i => Pix.ReadMem(i)).ToList();
        return new LanguageDetector(folder).Detect(pages, candidates.Split('+', StringSplitOptions.RemoveEmptyEntries));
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
    private string Check(string languages)
    {
        string[] codes = languages.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (codes.Length == 0 || codes.Length > 3 ||
            codes.Any(c => c.Any(ch => !char.IsAsciiLetterLower(ch) && ch != '_') || !File.Exists(Path.Combine(Folder(false), c + ".traineddata"))))
        {
            throw new ArgumentException("Unknown languages: " + languages);
        }
        return string.Join("+", codes);
    }
}
