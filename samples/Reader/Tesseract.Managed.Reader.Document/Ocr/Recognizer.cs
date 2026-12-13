using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Leptonica;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Import;

namespace Tesseract.Managed.Reader.Ocr;

/// <summary>The result of one page: the recognized page, or the reason why there is none.</summary>
public sealed record PageOutcome(int Index, OcrPage? Page, string? Error, TimeSpan Elapsed = default);

/// <summary>
/// Recognizes pages in the background. Pages are read from the source and recognized by the engines of the pool, as many
/// at the same time as the pool allows; the images of the pages that wait are not loaded, so a book of 500 pages needs
/// memory for a few images only.
/// </summary>
public static class Recognizer
{
    /// <summary>
    /// Recognizes the pages. <paramref name="onPage"/> is called from a worker thread when a page is ready, in the order
    /// of completion. Cancelling the token stops the pages that are running and the pages that wait; the call then throws
    /// <see cref="OperationCanceledException"/>. Pages that are done keep their results.
    /// <paramref name="onProgress"/>, if given, receives the page index and its progress, 0 to 100, from a worker thread:
    /// 0 when the page starts, then the progress of the engine.
    /// <paramref name="model"/>, the model of the pool, if given, also reads the big lone characters that the layout misses
    /// (see <see cref="LoneGlyphs"/>).
    /// </summary>
    public static async Task RunAsync(IPageSource source, IReadOnlyList<int> pages, OcrEnginePool pool,
                                      Action<PageOutcome> onPage, CancellationToken cancellationToken,
                                      Action<int, int>? onProgress = null, OcrModel? model = null)
    {
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = pool.MaxDegreeOfParallelism,
            CancellationToken = cancellationToken,
        };
        await Parallel.ForEachAsync(pages, options, async (index, token) =>
        {
            onPage(await RecognizePageAsync(source, index, pool, onProgress, model, token).ConfigureAwait(false));
        }).ConfigureAwait(false);
    }

    private static async Task<PageOutcome> RecognizePageAsync(IPageSource source, int index, OcrEnginePool pool,
                                                              Action<int, int>? onProgress, OcrModel? model, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            onProgress?.Invoke(index, 0);
            Pix image = await Task.Run(() => source.GetPage(index), token).ConfigureAwait(false);
            IProgress<int>? progress = onProgress == null ? null : new DirectProgress(value => onProgress(index, value));
            OcrPage page = await pool.RecognizeAsync(image, progress, token).ConfigureAwait(false);
            if (model != null)
            {
                page = LoneGlyphs.Add(page, image, model);
            }
            return new PageOutcome(index, page, null, clock.Elapsed);
        }
        catch (ImportException e)
        {
            return new PageOutcome(index, null, e.Message, clock.Elapsed);
        }
        catch (OcrException e)
        {
            return new PageOutcome(index, null, e.Message, clock.Elapsed);
        }
    }

    // Calls the action on the thread of the engine. Progress<T> would post to the thread pool, and the reports of one page
    // could then come in a different order.
    private sealed class DirectProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
