// Recognition on a server instead of this machine. The browser head can use one on its own site: the page in the browser stays
// the user interface (open, view, build, export), only the page images go to the server, as greyscale JPEG, and the recognized
// pages come back as JSON. The server is Tesseract.Managed.Reader.Server: the same engine with the same options.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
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

    // The books of the server: it keeps the file under its SHA-256 and recognizes it to the end, also when the page is closed.

    /// <summary>The book with this SHA-256, or null when the server does not have it.</summary>
    Task<ServerBook?> GetBookAsync(string id, CancellationToken token);

    /// <summary>
    /// Sends the file of a book in parts, from where an earlier upload stopped; the server checks it against the SHA-256.
    /// <paramref name="progress"/> gets the bytes sent and the size of the file after each part.
    /// </summary>
    Task<ServerBook> AddBookAsync(string id, string path, Action<long, long>? progress, CancellationToken token);

    /// <summary>Starts or extends the recognition of a book.</summary>
    Task<ServerBook> RecognizeBookAsync(string id, ServerRecognition request, CancellationToken token);

    /// <summary>Stops the recognition of a book; the recognized pages stay.</summary>
    Task StopBookAsync(string id);

    /// <summary>The recognized pages among the asked ones (50 at most), by page number.</summary>
    Task<Dictionary<int, OcrPage>> BookPagesAsync(string id, IReadOnlyList<int> pages, CancellationToken token);

    /// <summary>Starts the export of a book whose pages are all recognized; the server builds it.</summary>
    Task<ServerExportState> StartExportAsync(string id, ServerExport request, CancellationToken token);

    /// <summary>How far the export of a book is.</summary>
    Task<ServerExportState> ExportStateAsync(string id, CancellationToken token);

    /// <summary>Downloads the exported file of a book into the path.</summary>
    Task DownloadExportAsync(string id, string path, CancellationToken token);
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

    public async Task<ServerBook?> GetBookAsync(string id, CancellationToken token)
    {
        using HttpResponseMessage response = await http_.GetAsync($"api/books/{id}", token);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.ServerBook, token);
    }

    public async Task<ServerBook> AddBookAsync(string id, string path, Action<long, long>? progress, CancellationToken token)
    {
        // Parts of 4 MB: the page can tell how far the upload is (a browser does not report the progress of one request),
        // and a broken upload goes on from the last part.
        const int PartSize = 4 * 1024 * 1024;
        await using FileStream file = File.OpenRead(path);
        long sent = (await http_.GetFromJsonAsync($"api/books/{id}/upload", RemoteJson.Default.ServerUpload, token))?.Length ?? 0;
        if (sent > file.Length)
        {
            sent = 0;
        }
        var buffer = new byte[PartSize];
        int failures = 0;
        while (sent < file.Length)
        {
            progress?.Invoke(sent, file.Length);
            file.Position = sent;
            int count = await file.ReadAtLeastAsync(buffer, (int)Math.Min(PartSize, file.Length - sent), false, token);
            try
            {
                using var content = new ByteArrayContent(buffer, 0, count);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using HttpResponseMessage response = await http_.PutAsync($"api/books/{id}/upload?offset={sent}", content, token);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    // The server has another length (two pages sent the same file): go on from there.
                    sent = (await http_.GetFromJsonAsync($"api/books/{id}/upload", RemoteJson.Default.ServerUpload, token))?.Length ?? 0;
                    continue;
                }
                await ThrowIfFailedAsync(response, token);
                sent = (await response.Content.ReadFromJsonAsync(RemoteJson.Default.ServerUpload, token))?.Length ?? 0;
                failures = 0;
            }
            catch (HttpRequestException) when (++failures < 5)
            {
                // A phone may lose the network for a moment.
                await Task.Delay(TimeSpan.FromSeconds(3 * failures), token);
            }
        }
        progress?.Invoke(sent, file.Length);
        using HttpResponseMessage done =
            await http_.PostAsync($"api/books/{id}/upload/done?name={Uri.EscapeDataString(Path.GetFileName(path))}", null, token);
        await ThrowIfFailedAsync(done, token);
        return await done.Content.ReadFromJsonAsync(RemoteJson.Default.ServerBook, token)
               ?? throw new HttpRequestException("The server sent no book.");
    }

    public async Task<ServerBook> RecognizeBookAsync(string id, ServerRecognition request, CancellationToken token)
    {
        using HttpResponseMessage response =
            await http_.PostAsJsonAsync($"api/books/{id}/recognize", request, RemoteJson.Default.ServerRecognition, token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.ServerBook, token)
               ?? throw new HttpRequestException("The server sent no book.");
    }

    public async Task StopBookAsync(string id)
    {
        using HttpResponseMessage response = await http_.PostAsync($"api/books/{id}/stop", null);
        await ThrowIfFailedAsync(response, CancellationToken.None);
    }

    public async Task<Dictionary<int, OcrPage>> BookPagesAsync(string id, IReadOnlyList<int> pages, CancellationToken token)
    {
        using HttpResponseMessage response = await http_.GetAsync($"api/books/{id}/pages?list={string.Join(",", pages)}", token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.DictionaryInt32OcrPage, token) ?? new();
    }

    public async Task<ServerExportState> StartExportAsync(string id, ServerExport request, CancellationToken token)
    {
        using HttpResponseMessage response =
            await http_.PostAsJsonAsync($"api/books/{id}/export", request, RemoteJson.Default.ServerExport, token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.ServerExportState, token)
               ?? throw new HttpRequestException("The server sent no state.");
    }

    public async Task<ServerExportState> ExportStateAsync(string id, CancellationToken token)
    {
        using HttpResponseMessage response = await http_.GetAsync($"api/books/{id}/export", token);
        await ThrowIfFailedAsync(response, token);
        return await response.Content.ReadFromJsonAsync(RemoteJson.Default.ServerExportState, token)
               ?? throw new HttpRequestException("The server sent no state.");
    }

    public async Task DownloadExportAsync(string id, string path, CancellationToken token)
    {
        using HttpResponseMessage response = await http_.GetAsync($"api/books/{id}/export/file", token);
        await ThrowIfFailedAsync(response, token);
        await using Stream target = File.Create(path);
        await response.Content.CopyToAsync(target, token);
    }

    /// <summary>
    /// The SHA-256 of a file as 64 lowercase hex digits: the id of its book on the server. Read in parts that give the views
    /// their turn, since the browser has one thread.
    /// </summary>
    public static async Task<string> HashAsync(string path, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using FileStream file = File.OpenRead(path);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = await file.ReadAsync(buffer, token)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await Task.Yield();
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task ThrowIfFailedAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        string text = await response.Content.ReadAsStringAsync(token);
        // The server explains a refused request in {"error": "..."}.
        try
        {
            if (JsonDocument.Parse(text).RootElement.TryGetProperty("error", out JsonElement error) && error.GetString() is { } message)
            {
                text = message;
            }
        }
        catch (JsonException)
        {
        }
        throw new HttpRequestException(response.StatusCode == HttpStatusCode.ServiceUnavailable
                                           ? "The server is busy; try again in a minute."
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
[JsonSerializable(typeof(ServerBook))]
[JsonSerializable(typeof(ServerRecognition))]
[JsonSerializable(typeof(ServerUpload))]
[JsonSerializable(typeof(ServerExport))]
[JsonSerializable(typeof(ServerExportState))]
[JsonSerializable(typeof(Dictionary<int, OcrPage>))]
public sealed partial class RemoteJson : JsonSerializerContext
{
}
