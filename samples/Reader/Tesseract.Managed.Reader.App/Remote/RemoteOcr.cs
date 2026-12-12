// Recognition on a server instead of this machine. The browser head can use one on its own site: the page in the browser stays
// the user interface (open, view, build, export), only the page images go to the server, as greyscale JPEG, and the recognized
// pages come back as JSON. The server is Tesseract.Managed.Reader.Server: the same engine with the same options.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Tesseract.Managed.Reader.Document;

namespace Tesseract.Managed.Reader.Remote;

/// <summary>Recognition and language detection on a server.</summary>
public interface IRemoteOcr
{
    /// <summary>Recognizes one page image (JPEG or PNG) with the given languages; with the searchable PDF of the page if asked.</summary>
    Task<OcrPage> RecognizeAsync(byte[] image, IReadOnlyList<string> languages, bool best, bool pdf, CancellationToken token);

    /// <summary>Detects the language among the candidates from a few page images.</summary>
    Task<LanguageDetectionResult> DetectAsync(IReadOnlyList<byte[]> images, IReadOnlyList<string> candidates, bool best,
                                              CancellationToken token);
}

/// <summary>The client of Tesseract.Managed.Reader.Server.</summary>
public sealed class RemoteOcrClient : IRemoteOcr
{
    private readonly HttpClient http_;

    /// <summary>Makes a client for the server at the given address (the site of the page: same origin).</summary>
    public RemoteOcrClient(Uri server)
    {
        // Recognition waits in the queue of the server when others are using it.
        http_ = new HttpClient { BaseAddress = server, Timeout = TimeSpan.FromMinutes(10) };
    }

    /// <summary>True if the server answers.</summary>
    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            using HttpResponseMessage response = await http_.GetAsync("api/health");
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>
    /// The page image as it goes to the server: greyscale JPEG, a few hundred kilobytes for a scanned page. A black and white
    /// page goes as it is, in PNG: smaller still, and without the grey copy.
    /// </summary>
    public static byte[] Encode(Pix page)
    {
        if (page.Depth == 1)
        {
            return Pix.WriteMemPng(page, 0);
        }
        Pix grey = page.ConvertTo8(false);
        return Pix.WriteMemJpeg(grey, 85, 0);
    }

    public async Task<OcrPage> RecognizeAsync(byte[] image, IReadOnlyList<string> languages, bool best, bool pdf, CancellationToken token)
    {
        string query = $"api/ocr?lang={Uri.EscapeDataString(string.Join("+", languages))}&best={(best ? 1 : 0)}&pdf={(pdf ? 1 : 0)}";
        using var content = new ByteArrayContent(image);
        bool png = image.Length > 4 && image[0] == 0x89 && image[1] == 'P' && image[2] == 'N' && image[3] == 'G';
        content.Headers.ContentType = new MediaTypeHeaderValue(png ? "image/png" : "image/jpeg");
        using HttpResponseMessage response = await http_.PostAsync(query, content, token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.OcrPage, token)
               ?? throw new HttpRequestException("The server sent no page.");
    }

    public async Task<LanguageDetectionResult> DetectAsync(IReadOnlyList<byte[]> images, IReadOnlyList<string> candidates, bool best,
                                                           CancellationToken token)
    {
        string query = $"api/detect?candidates={Uri.EscapeDataString(string.Join("+", candidates))}&best={(best ? 1 : 0)}";
        using var form = new MultipartFormDataContent();
        for (int i = 0; i < images.Count; i++)
        {
            var part = new ByteArrayContent(images[i]);
            part.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(part, "pages", $"page{i}.jpg");
        }
        using HttpResponseMessage response = await http_.PostAsync(query, form, token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.LanguageDetectionResult, token)
               ?? throw new HttpRequestException("The server sent no result.");
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        string text = await response.Content.ReadAsStringAsync(token);
        throw new HttpRequestException(response.StatusCode == HttpStatusCode.ServiceUnavailable
                                           ? "The server is busy; try again in a minute, or recognize on this computer (Settings)."
                                           : $"The server answered {(int)response.StatusCode}: {text}");
    }
}

/// <summary>
/// The JSON of the server, generated at build time: the browser build is trimmed, so reflection cannot be relied on. The
/// names are camelCase and the enums are names, as ASP.NET Core writes them; the symbol choices are tuples, hence the fields.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, IncludeFields = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(OcrPage))]
[JsonSerializable(typeof(LanguageDetectionResult))]
public sealed partial class RemoteJson : JsonSerializerContext
{
}
