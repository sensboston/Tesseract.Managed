// The .NET facade (layer 2, M5.6 step B): the pool of engines over one model. No counterpart in upstream.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;

namespace Tesseract;

/// <summary>
/// N engines over one <see cref="OcrModel"/>: the way to use many cores. Engines are made on demand up to the limit, rented for
/// one page and returned, so the network and the dictionaries are in memory once. The results are the same as with one
/// engine, for any degree of parallelism.
/// </summary>
/// <remarks>
/// <para>
/// For throughput in a long-lived process (a server, a batch job) use Server GC and turn off concurrent GC:
/// <c>&lt;ServerGarbageCollector&gt;true&lt;/ServerGarbageCollector&gt;</c> and
/// <c>&lt;ConcurrentGarbageCollection&gt;false&lt;/ConcurrentGarbageCollection&gt;</c> in the project file. The reason is
/// measured: the engines share no state, so the gap to ideal scaling is a cold start
/// and garbage collections that stop all threads, which Server GC without concurrent GC reduces.
/// </para>
/// <para>
/// The calls can be made from any thread. The work runs on the thread pool.
/// </para>
/// </remarks>
public sealed class OcrEnginePool : IDisposable
{
    private readonly OcrModel model_;
    private readonly OcrOptions options_;
    private readonly SemaphoreSlim gate_;
    private readonly ConcurrentStack<OcrEngine> idle_ = new ConcurrentStack<OcrEngine>();
    private bool disposed_;

    /// <summary>Makes a pool; no engine is made until the first call.</summary>
    /// <param name="model">The model.</param>
    /// <param name="options">The options of every engine; null for the defaults.</param>
    /// <param name="maxDegreeOfParallelism">The most engines, and so the most pages recognized at the same time; 0 or less means Environment.ProcessorCount.</param>
    public OcrEnginePool(OcrModel model, OcrOptions? options = null, int maxDegreeOfParallelism = 0)
    {
        ArgumentNullException.ThrowIfNull(model);
        model_ = model;
        options_ = options ?? new OcrOptions();
        MaxDegreeOfParallelism = maxDegreeOfParallelism > 0 ? maxDegreeOfParallelism : Environment.ProcessorCount;
        gate_ = new SemaphoreSlim(MaxDegreeOfParallelism, MaxDegreeOfParallelism);
    }

    /// <summary>The most pages that are recognized at the same time.</summary>
    public int MaxDegreeOfParallelism { get; }

    /// <summary>Recognizes an image on an engine of the pool.</summary>
    /// <param name="image">The image.</param>
    /// <param name="progress">Receives the progress of this page, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(Pix image, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return WithEngineAsync(engine => engine.RecognizeAsync(image, progress, cancellationToken), cancellationToken);
    }

    /// <summary>Recognizes an image file on an engine of the pool.</summary>
    /// <param name="path">The path.</param>
    /// <param name="progress">Receives the progress of this page, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(string path, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return WithEngineAsync(engine => engine.RecognizeAsync(path, progress, cancellationToken), cancellationToken);
    }

    /// <summary>Recognizes an encoded image on an engine of the pool.</summary>
    /// <param name="encodedImage">The stream; it is read to the end when an engine is free.</param>
    /// <param name="progress">Receives the progress of this page, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(Stream encodedImage, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return WithEngineAsync(engine => engine.RecognizeAsync(encodedImage, progress, cancellationToken),
                               cancellationToken);
    }

    /// <summary>Recognizes raw pixels on an engine of the pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="progress">Receives the progress of this page, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        byte[] copy = pixels.ToArray();
        return WithEngineAsync(
            engine => engine.RecognizeAsync(copy, width, height, bytesPerPixel, stride, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>Recognizes raw pixels of a known resolution on an engine of the pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">The resolution of the pixels in pixels per inch, more than 0; see
    /// <see cref="OcrEngine.Recognize(ReadOnlySpan{byte}, int, int, int, int, int)"/>.</param>
    /// <param name="progress">Receives the progress, 0 to 100; null for none.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the recognition.</param>
    /// <returns>The page.</returns>
    public Task<OcrPage> RecognizeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                        int resolution, IProgress<int>? progress = null,
                                        CancellationToken cancellationToken = default)
    {
        OcrEngine.CheckResolution(resolution);
        byte[] copy = pixels.ToArray();
        return WithEngineAsync(
            engine => engine.RecognizeAsync(copy, width, height, bytesPerPixel, stride, resolution, progress, cancellationToken),
            cancellationToken);
    }

    /// <summary>Analyzes the layout of an image on an engine of the pool, without recognizing the words; see <see cref="OcrEngine.Analyze(Pix)"/>.</summary>
    /// <param name="image">The image.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine, and the call before the analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(Pix image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        return WithEngineAsync(engine => engine.AnalyzeAsync(image, cancellationToken), cancellationToken);
    }

    /// <summary>Analyzes the layout of an image file on an engine of the pool, without recognizing the words.</summary>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine, and the call before the analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return WithEngineAsync(engine => engine.AnalyzeAsync(path, cancellationToken), cancellationToken);
    }

    /// <summary>Analyzes the layout of an encoded image on an engine of the pool, without recognizing the words.</summary>
    /// <param name="encodedImage">The stream; it is read to the end when an engine is free.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine, and the call before the analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(Stream encodedImage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encodedImage);
        return WithEngineAsync(engine => engine.AnalyzeAsync(encodedImage, cancellationToken), cancellationToken);
    }

    /// <summary>Analyzes the layout of raw pixels on an engine of the pool, without recognizing the words.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel.</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine, and the call before the analysis starts or after it ends.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                      CancellationToken cancellationToken = default)
    {
        byte[] copy = pixels.ToArray();
        return WithEngineAsync(
            engine => engine.AnalyzeAsync(copy, width, height, bytesPerPixel, stride, cancellationToken), cancellationToken);
    }

    /// <summary>Analyzes the layout of raw pixels of a known resolution on an engine of the pool.</summary>
    /// <param name="pixels">The pixels; they are copied before the call returns.</param>
    /// <param name="width">The width in pixels.</param>
    /// <param name="height">The height in pixels.</param>
    /// <param name="bytesPerPixel">1 for grey, 3 or 4 for color, 0 for a binary image with one bit per pixel (1 is white).</param>
    /// <param name="stride">The bytes per line.</param>
    /// <param name="resolution">The resolution of the pixels in pixels per inch, more than 0; see
    /// <see cref="OcrEngine.Recognize(ReadOnlySpan{byte}, int, int, int, int, int)"/>.</param>
    /// <param name="cancellationToken">Cancels the wait for an engine and the call before or after the analysis.</param>
    /// <returns>The page without words.</returns>
    public Task<OcrPage> AnalyzeAsync(ReadOnlyMemory<byte> pixels, int width, int height, int bytesPerPixel, int stride,
                                      int resolution, CancellationToken cancellationToken = default)
    {
        OcrEngine.CheckResolution(resolution);
        byte[] copy = pixels.ToArray();
        return WithEngineAsync(
            engine => engine.AnalyzeAsync(copy, width, height, bytesPerPixel, stride, resolution, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// Recognizes many image files, up to <see cref="MaxDegreeOfParallelism"/> at the same time. The files are taken from
    /// the sequence as the pages are consumed.
    /// </summary>
    /// <param name="paths">The paths.</param>
    /// <param name="preserveOrder">True to give the pages in the order of the paths; false to give each page as soon as it is ready.</param>
    /// <param name="cancellationToken">Cancels the pages that are still waiting or running; the enumeration then throws.</param>
    /// <returns>The pages.</returns>
    public async IAsyncEnumerable<OcrPage> RecognizeManyAsync(
        IEnumerable<string> paths, bool preserveOrder = true,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = new List<Task<OcrPage>>();
        try
        {
            foreach (string path in paths)
            {
                if (running.Count >= MaxDegreeOfParallelism)
                {
                    Task<OcrPage> done = preserveOrder
                                             ? running[0]
                                             : await Task.WhenAny(running).ConfigureAwait(false);
                    running.Remove(done);
                    yield return await done.ConfigureAwait(false);
                }
                running.Add(RecognizeAsync(path, null, linked.Token));
            }
            while (running.Count > 0)
            {
                Task<OcrPage> done = preserveOrder ? running[0] : await Task.WhenAny(running).ConfigureAwait(false);
                running.Remove(done);
                yield return await done.ConfigureAwait(false);
            }
        }
        finally
        {
            linked.Cancel();
            foreach (Task<OcrPage> task in running)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The pages that were abandoned; their errors are not interesting.
                }
            }
        }
    }

    /// <summary>Disposes the engines that are not in use. Calls that run now finish; later calls throw <see cref="ObjectDisposedException"/>.</summary>
    public void Dispose()
    {
        disposed_ = true;
        while (idle_.TryPop(out OcrEngine? engine))
        {
            engine.Dispose();
        }
    }

    // Rents an engine (waits for a free slot), runs the work and returns the engine.
    private async Task<OcrPage> WithEngineAsync(Func<OcrEngine, Task<OcrPage>> work, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed_, this);
        await gate_.WaitAsync(token).ConfigureAwait(false);
        OcrEngine? engine = null;
        try
        {
            if (!idle_.TryPop(out engine))
            {
                engine = new OcrEngine(model_, options_);
            }
            return await work(engine).ConfigureAwait(false);
        }
        finally
        {
            if (engine != null)
            {
                if (disposed_)
                {
                    engine.Dispose();
                }
                else
                {
                    idle_.Push(engine);
                }
            }
            gate_.Release();
        }
    }
}
