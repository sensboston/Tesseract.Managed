// A sample of the .NET facade in a server (ASP.NET Core minimal API).
//
//   POST /ocr   the body is an encoded image (PNG, JPEG, TIFF, ...); the answer is the OcrPage as JSON.
//   GET  /      a one line description.
//
// One OcrModel and one OcrEnginePool live for the whole process: the network and the dictionaries are in memory once and the
// pool recognizes up to ProcessorCount pages at the same time. The tessdata directory and the language come from the
// configuration ("Tessdata", "Language") or from TESSDATA_PREFIX; for example:
//
//   dotnet run -- --Tessdata /path/to/tessdata --Language eng
using System;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Tesseract;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string? tessdata = builder.Configuration["Tessdata"] ?? Environment.GetEnvironmentVariable("TESSDATA_PREFIX");
if (string.IsNullOrEmpty(tessdata))
{
    Console.Error.WriteLine("Give the tessdata directory: --Tessdata DIR or the environment variable TESSDATA_PREFIX.");
    return 1;
}
string language = builder.Configuration["Language"] ?? "eng";

// The enums as names, and the (text, confidence) tuples of the symbol choices as objects.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.IncludeFields = true;
});

OcrModel model = OcrModel.Load(tessdata, language);
builder.Services.AddSingleton(model);
builder.Services.AddSingleton(new OcrEnginePool(model));

WebApplication app = builder.Build();

app.MapGet("/", () => "POST an image to /ocr to get the OcrPage as JSON.");

app.MapPost("/ocr", async (HttpRequest request, OcrEnginePool pool, CancellationToken cancellationToken) =>
{
    try
    {
        // Kestrel does not allow synchronous reads of the body; the pool reads a stream on its own thread, so give it a copy.
        using var body = new MemoryStream();
        await request.Body.CopyToAsync(body, cancellationToken);
        body.Position = 0;
        OcrPage page = await pool.RecognizeAsync(body, null, cancellationToken);
        return Results.Ok(page);
    }
    catch (OcrException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.Run();
return 0;
