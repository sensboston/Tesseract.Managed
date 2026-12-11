// The .NET facade (layer 2): fetching the language models at runtime, on request of the application. No counterpart in upstream.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Tesseract.CCUtil;

namespace Tesseract;

/// <summary>Which models to use: the small and fast ones (tessdata_fast) or the big and more exact ones (tessdata_best).</summary>
public enum ModelVariant
{
    /// <summary>The integer models of tessdata_fast.</summary>
    Fast,

    /// <summary>The float models of tessdata_best.</summary>
    Best,
}

/// <summary>The progress of the download of one model file.</summary>
/// <param name="Language">The language of the file, for example "rus".</param>
/// <param name="BytesReceived">The bytes that are received so far in the current attempt.</param>
/// <param name="TotalBytes">The size of the file (known from the manifest).</param>
public readonly record struct ModelDownloadProgress(string Language, long BytesReceived, long? TotalBytes);

/// <summary>
/// Finds the .traineddata files of the languages and, when the application asks for it, downloads a missing one into a cache
/// folder: nothing is downloaded anywhere else and nothing is built into the package. The downloaded files are the ones of
/// tessdata_fast and tessdata_best at fixed commits; a built-in manifest lists them with their sizes and SHA-256, and a
/// downloaded file is used only when it matches.
/// </summary>
/// <remarks>
/// <para>Lookup order (<see cref="Resolve"/>): the explicit folders of <see cref="OcrModelStoreOptions"/>, the folder
/// <c>tessdata/&lt;variant&gt;</c> next to the application (where the model packages put their files), the folder of the
/// environment variable TESSDATA_PREFIX, and last the per-user cache folder (which has one subfolder for each variant).
/// A file that matches the manifest wins over an external one wherever it is. An external file (one that does not match,
/// for example from a Tesseract installation) is accepted only when its LSTM component can be read. Only the cache is
/// written. A file in the cache that does not match the manifest is replaced by a download.</para>
/// <para>A download goes to a temporary file in the same folder and is renamed when size and hash are right, so a partial
/// file never has the final name. A transient failure (network error, HTTP 408, 429 or 5xx, a short body) is tried again
/// up to three times with growing pauses. Two calls for the same file in one process share one download. Known limit: two
/// processes that fetch the same file at the same time do not coordinate; both write their own temporary file and the
/// last rename wins, which is safe because both files are verified. Leftover <c>.part</c> files of a killed process can be
/// deleted.</para>
/// <para>The class has no reflection and no telemetry: it works with trimming and NativeAOT, and the only host it
/// talks to is raw.githubusercontent.com.</para>
/// </remarks>
public sealed class OcrModelStore
{
    private const int MaxAttempts = 3;
    private const int CopyBufferSize = 81920;

    // One HttpClient for all stores that were not given their own.
    private static readonly Lazy<HttpClient> SharedClient = new Lazy<HttpClient>(() => new HttpClient());

    // The locks and the verified files live as long as the process and are keyed by the full path of the file, so two stores
    // over the same folder share them.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks =
        new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, VerifiedFile> Verified =
        new ConcurrentDictionary<string, VerifiedFile>(StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<string, VerifiedFile> LstmReadable =
        new ConcurrentDictionary<string, VerifiedFile>(StringComparer.Ordinal);

    private readonly string cacheDirectory_;
    private readonly string[] explicitDirectories_;
    private readonly HttpClient httpClient_;
    private readonly ModelManifest manifest_;
    private readonly IModelEnvironment environment_;
    private readonly TimeSpan retryDelay_;

    /// <summary>Makes a store over a cache directory. The directory is created when a model is downloaded.</summary>
    /// <param name="cacheDirectory">The folder for the downloads; see <see cref="DefaultCacheDirectory"/> for a good choice.</param>
    /// <param name="httpClient">The client for the downloads; null uses one shared client of the process.</param>
    public OcrModelStore(string cacheDirectory, HttpClient? httpClient = null)
        : this(MakeOptions(cacheDirectory), httpClient)
    {
    }

    /// <summary>Makes a store from options.</summary>
    /// <param name="options">The cache folder and the explicit folders.</param>
    /// <param name="httpClient">The client for the downloads; null uses one shared client of the process.</param>
    public OcrModelStore(OcrModelStoreOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, ModelManifest.Default, SystemModelEnvironment.Instance, TimeSpan.FromSeconds(1))
    {
    }

    // For the tests: another manifest and environment, and short pauses.
    internal OcrModelStore(OcrModelStoreOptions options, HttpClient? httpClient, ModelManifest manifest,
                           IModelEnvironment environment, TimeSpan retryDelay)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(environment);
        string cache = string.IsNullOrEmpty(options.CacheDirectory) ? environment.DefaultCacheDirectory : options.CacheDirectory;
        cacheDirectory_ = Path.GetFullPath(cache);
        var explicitDirectories = new List<string>();
        foreach (string directory in options.ExplicitDirectories)
        {
            ArgumentException.ThrowIfNullOrEmpty(directory);
            explicitDirectories.Add(Path.GetFullPath(directory));
        }
        explicitDirectories_ = explicitDirectories.ToArray();
        httpClient_ = httpClient ?? SharedClient.Value;
        manifest_ = manifest;
        environment_ = environment;
        retryDelay_ = retryDelay;
    }

    /// <summary>
    /// The per-user folder for the downloads: <c>%LOCALAPPDATA%\Tesseract.Managed\tessdata</c> on Windows,
    /// <c>$XDG_DATA_HOME/tesseract-managed/tessdata</c> (or <c>~/.local/share/tesseract-managed/tessdata</c>) on Linux and
    /// <c>~/Library/Application Support/Tesseract.Managed/tessdata</c> on macOS.
    /// </summary>
    public static string DefaultCacheDirectory => SystemModelEnvironment.Instance.DefaultCacheDirectory;

    /// <summary>The language codes that the pinned commit of a variant has, sorted; the script models are "script/Latin" and so on.</summary>
    /// <param name="variant">The variant.</param>
    /// <returns>The language codes.</returns>
    public IReadOnlyList<string> AvailableLanguages(ModelVariant variant)
    {
        CheckVariant(variant);
        return manifest_.Languages(variant);
    }

    /// <summary>
    /// Looks for a model file without the network, in the order that is described in the remarks of the class. Nothing is
    /// written. The hash of a file is computed once in a process.
    /// </summary>
    /// <param name="language">The language code.</param>
    /// <param name="variant">The variant.</param>
    /// <returns>The file, or null when no source has a suitable one.</returns>
    /// <exception cref="ArgumentException">The manifest has no such language.</exception>
    public ResolvedModel? Resolve(string language, ModelVariant variant)
    {
        return ResolveCore(Lookup(language, variant));
    }

    /// <summary>Tells whether a verified model file (matching the manifest) is found by <see cref="Resolve"/>, so that no network is needed.</summary>
    /// <param name="language">The language code.</param>
    /// <param name="variant">The variant.</param>
    /// <returns>True when a verified file is there.</returns>
    /// <exception cref="ArgumentException">The manifest has no such language.</exception>
    public bool IsCached(string language, ModelVariant variant)
    {
        ResolvedModel? found = Resolve(language, variant);
        return found != null && found.Verified;
    }

    /// <summary>Makes sure that a model file is available: <see cref="Resolve"/> first, a download into the cache only when nothing suitable is found.</summary>
    /// <param name="language">The language code, for example "rus" or "script/Cyrillic".</param>
    /// <param name="variant">The variant.</param>
    /// <param name="progress">Receives the bytes of the download; not called when no download is needed.</param>
    /// <param name="ct">Cancels the call; a download that is cancelled leaves no file.</param>
    /// <returns>The tessdata folder that holds the file.</returns>
    /// <exception cref="ArgumentException">The manifest has no such language.</exception>
    /// <exception cref="OcrException">The download failed (the message has the URL and the reason) or the data does not match the manifest.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public async Task<string> EnsureAsync(string language, ModelVariant variant, IProgress<ModelDownloadProgress>? progress = null,
                                          CancellationToken ct = default)
    {
        ResolvedModel model = await EnsureCoreAsync(Lookup(language, variant), progress, ct).ConfigureAwait(false);
        return model.Directory;
    }

    /// <summary>
    /// Makes sure that every language is available and loads them as one model. When the files are in different folders
    /// they are copied into a temporary folder for the load.
    /// </summary>
    /// <param name="languages">The languages in the form of the engine, for example "rus+eng".</param>
    /// <param name="variant">The variant.</param>
    /// <param name="progress">Receives the bytes of every download.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The loaded model.</returns>
    /// <exception cref="ArgumentException">No language is given, or the manifest does not have one of them.</exception>
    /// <exception cref="OcrException">A download failed or the model cannot be loaded.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public async Task<OcrModel> LoadAsync(string languages, ModelVariant variant, IProgress<ModelDownloadProgress>? progress = null,
                                          CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(languages);
        string[] codes = languages.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (codes.Length == 0)
        {
            throw new ArgumentException("At least one language is required.", nameof(languages));
        }
        // Check all names before the first download.
        foreach (string code in codes)
        {
            Lookup(code, variant);
        }
        var models = new List<ResolvedModel>();
        foreach (string code in codes)
        {
            models.Add(await EnsureCoreAsync(Lookup(code, variant), progress, ct).ConfigureAwait(false));
        }
        string folder = models[0].Directory;
        bool sameFolder = true;
        foreach (ResolvedModel model in models)
        {
            sameFolder &= string.Equals(model.Directory, folder, StringComparison.Ordinal);
        }
        if (sameFolder)
        {
            return await Task.Run(() => OcrModel.Load(folder, codes), ct).ConfigureAwait(false);
        }
        return await Task.Run(() => LoadFromMixedFolders(codes, models), ct).ConfigureAwait(false);
    }

    private async Task<ResolvedModel> EnsureCoreAsync(ModelManifestEntry entry, IProgress<ModelDownloadProgress>? progress,
                                                      CancellationToken ct)
    {
        ResolvedModel? found = ResolveCore(entry);
        if (found != null)
        {
            return found;
        }

        string path = CachePath(entry);
        SemaphoreSlim gate = PathLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The caller that held the gate may have fetched the file.
            found = ResolveCore(entry);
            if (found != null)
            {
                return found;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await DownloadWithRetriesAsync(entry, path, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
        return new ResolvedModel(path, ModelSource.Cache, true, VariantDirectory(entry.Variant));
    }

    private static OcrModelStoreOptions MakeOptions(string cacheDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(cacheDirectory);
        return new OcrModelStoreOptions { CacheDirectory = cacheDirectory };
    }

    private static void CheckVariant(ModelVariant variant)
    {
        if (variant != ModelVariant.Fast && variant != ModelVariant.Best)
        {
            throw new ArgumentOutOfRangeException(nameof(variant));
        }
    }

    private ModelManifestEntry Lookup(string language, ModelVariant variant)
    {
        ArgumentNullException.ThrowIfNull(language);
        CheckVariant(variant);
        ModelManifestEntry? entry = manifest_.Find(language, variant);
        if (entry == null)
        {
            throw new ArgumentException("There is no " + VariantName(variant) + " model for the language '" + language + "'.", nameof(language));
        }
        return entry;
    }

    private static string VariantName(ModelVariant variant)
    {
        return variant == ModelVariant.Best ? "best" : "fast";
    }

    private string VariantDirectory(ModelVariant variant)
    {
        return Path.Combine(cacheDirectory_, VariantName(variant));
    }

    private static string RelativePath(ModelManifestEntry entry)
    {
        return entry.Path.Replace('/', Path.DirectorySeparatorChar);
    }

    private string CachePath(ModelManifestEntry entry)
    {
        return Path.Combine(VariantDirectory(entry.Variant), RelativePath(entry));
    }

    // The folders to look in, in the order of the lookup. Package and cache folders hold the files of one variant.
    // TODO: the folders where an installed Tesseract keeps its models (/usr/share/tesseract-ocr/5/tessdata, Homebrew,
    // %ProgramFiles%\Tesseract-OCR\tessdata) are not searched yet.
    private List<(string Directory, ModelSource Source)> Candidates(ModelVariant variant)
    {
        var list = new List<(string, ModelSource)>();
        foreach (string directory in explicitDirectories_)
        {
            list.Add((directory, ModelSource.Explicit));
        }
        list.Add((Path.Combine(environment_.AppBaseDirectory, "tessdata", VariantName(variant)), ModelSource.Package));
        string? prefix = environment_.GetVariable("TESSDATA_PREFIX");
        if (!string.IsNullOrEmpty(prefix))
        {
            list.Add((prefix, ModelSource.Environment));
        }
        list.Add((VariantDirectory(variant), ModelSource.Cache));
        return list;
    }

    private ResolvedModel? ResolveCore(ModelManifestEntry entry)
    {
        List<(string Directory, ModelSource Source)> candidates = Candidates(entry.Variant);
        string relative = RelativePath(entry);
        // First pass: a file of the pinned commit, from the first source that has one.
        foreach ((string directory, ModelSource source) in candidates)
        {
            string path = Path.Combine(directory, relative);
            if (IsVerified(path, entry))
            {
                return new ResolvedModel(path, source, true, directory);
            }
        }
        // Second pass: an external file. The packages and the cache only hold our own files.
        foreach ((string directory, ModelSource source) in candidates)
        {
            if (source == ModelSource.Cache || source == ModelSource.Package)
            {
                continue;
            }
            string path = Path.Combine(directory, relative);
            if (File.Exists(path) && HasReadableLstm(path))
            {
                return new ResolvedModel(path, source, false, directory);
            }
        }
        return null;
    }

    // True when the file opens as a traineddata that has the LSTM component (what the LSTM-only engine needs).
    private static bool HasReadableLstm(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return false;
        }
        var stamp = new VerifiedFile(info.Length, info.LastWriteTimeUtc.Ticks);
        if (LstmReadable.TryGetValue(path, out VerifiedFile known) && known.Equals(stamp))
        {
            return true;
        }
        try
        {
            var manager = new TessdataManager();
            if (!manager.Init(path) || !manager.IsLSTMAvailable())
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                                          || exception is InvalidOperationException || exception is ArgumentException)
        {
            return false;
        }
        LstmReadable[path] = stamp;
        return true;
    }

    // The engine loads all languages from one folder: gather the files in a temporary one.
    private static OcrModel LoadFromMixedFolders(string[] codes, List<ResolvedModel> models)
    {
        string temp = Path.Combine(Path.GetTempPath(), "tesseract-models-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (int i = 0; i < codes.Length; i++)
            {
                string target = Path.Combine(temp, codes[i].Replace('/', Path.DirectorySeparatorChar) + ".traineddata");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(models[i].Path, target, overwrite: true);
            }
            return OcrModel.Load(temp, codes);
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // A leftover folder in the temp area is harmless.
            }
        }
    }

    // True when the file is there and its size and hash match. A file that was verified in this process and has the same
    // size and time of change is not read again.
    private static bool IsVerified(string path, ModelManifestEntry entry)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != entry.Size)
        {
            Verified.TryRemove(path, out _);
            return false;
        }
        var stamp = new VerifiedFile(info.Length, info.LastWriteTimeUtc.Ticks);
        if (Verified.TryGetValue(path, out VerifiedFile known) && known.Equals(stamp))
        {
            return true;
        }
        string actual;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            return false;
        }
        if (!string.Equals(actual, entry.Sha256, StringComparison.Ordinal))
        {
            Verified.TryRemove(path, out _);
            return false;
        }
        Verified[path] = stamp;
        return true;
    }

    private async Task DownloadWithRetriesAsync(ModelManifestEntry entry, string path, IProgress<ModelDownloadProgress>? progress,
                                                CancellationToken ct)
    {
        string url = manifest_.Url(entry);
        bool replacing = File.Exists(path);
        Exception? last = null;
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadOnceAsync(entry, url, path, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidDataException exception)
            {
                // The data is complete but is not the file of the manifest: another try would get the same.
                throw Failure(entry, url, exception.Message, replacing, exception);
            }
            catch (HttpRequestException exception) when (!IsTransient(exception))
            {
                throw Failure(entry, url, exception.Message, replacing, exception);
            }
            catch (Exception exception) when (exception is HttpRequestException || exception is IOException
                                              || exception is UnauthorizedAccessException
                                              || exception is OperationCanceledException)
            {
                // A network error, a bad status that can pass, a short body, or the timeout of the client.
                last = exception;
            }
            if (attempt < MaxAttempts)
            {
                TimeSpan pause = TimeSpan.FromTicks(retryDelay_.Ticks << (attempt - 1));
                if (pause > TimeSpan.Zero)
                {
                    await Task.Delay(pause, ct).ConfigureAwait(false);
                }
            }
        }
        throw Failure(entry, url, last!.Message + " (after " + MaxAttempts.ToString(CultureInfo.InvariantCulture) + " attempts)", replacing, last);
    }

    private static OcrException Failure(ModelManifestEntry entry, string url, string reason, bool replacing, Exception inner)
    {
        string note = replacing ? " The file in the cache does not match the manifest." : string.Empty;
        return new OcrException("Cannot get the " + VariantName(entry.Variant) + " model '" + entry.Language + "' from " + url + ": "
            + reason + "." + note, inner);
    }

    private static bool IsTransient(HttpRequestException exception)
    {
        if (exception.StatusCode is not HttpStatusCode status)
        {
            return true;
        }
        int code = (int)status;
        return code == 408 || code == 429 || code >= 500;
    }

    // One attempt: stream the body to a temporary file in the folder of the target, check size and hash, then rename it.
    private async Task DownloadOnceAsync(ModelManifestEntry entry, string url, string path, IProgress<ModelDownloadProgress>? progress,
                                         CancellationToken ct)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await httpClient_.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException("HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + " "
                    + response.ReasonPhrase, null, response.StatusCode);
            }
            long received = 0;
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using Stream body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, FileOptions.Asynchronous))
                {
                    progress?.Report(new ModelDownloadProgress(entry.Language, 0, entry.Size));
                    byte[] buffer = new byte[CopyBufferSize];
                    int count;
                    while ((count = await body.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        received += count;
                        if (received > entry.Size)
                        {
                            throw new IOException("the server sent more than the expected " + entry.Size.ToString(CultureInfo.InvariantCulture) + " bytes");
                        }
                        hash.AppendData(buffer, 0, count);
                        await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                        progress?.Report(new ModelDownloadProgress(entry.Language, received, entry.Size));
                    }
                    await output.FlushAsync(ct).ConfigureAwait(false);
                }
                if (received != entry.Size)
                {
                    throw new IOException("size mismatch: got " + received.ToString(CultureInfo.InvariantCulture) + " bytes, expected "
                        + entry.Size.ToString(CultureInfo.InvariantCulture));
                }
                string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actual, entry.Sha256, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("SHA-256 mismatch: got " + actual + ", expected " + entry.Sha256);
                }
            }
            File.Move(temp, path, overwrite: true);
            var info = new FileInfo(path);
            Verified[path] = new VerifiedFile(info.Length, info.LastWriteTimeUtc.Ticks);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // A leftover .part file is harmless.
            }
        }
    }

    private readonly record struct VerifiedFile(long Length, long LastWriteTicks);
}
