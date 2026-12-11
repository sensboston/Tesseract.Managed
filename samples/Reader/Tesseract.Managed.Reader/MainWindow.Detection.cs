using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Leptonica;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Import;
using Tesseract.Managed.Reader.Settings;

namespace Tesseract.Managed.Reader;

// The language of the book is found in the background as soon as the book is open (and again when the languages or the models
// change), so that Recognize finds it ready instead of making the user wait for it. It also warms up the engine.
public partial class MainWindow
{
    // The most pages the detection may read before it has the samples it needs.
    private const int DetectionPages = 6;

    private Task<LanguageDetectionResult>? detection_;
    private string detectionKey_ = "";
    private CancellationTokenSource? detectionCancel_;

    // What a detection depends on: the book, the folder of the models and the candidate languages. Null when there is
    // nothing to detect (no book, no models, or the languages are ticked by hand).
    private (string Key, string Folder, IReadOnlyList<string> Candidates)? DetectionInput()
    {
        string? folder = settings_.ResolveModelFolder();
        if (book_ == null || folder == null || !settings_.AutoLanguage)
        {
            return null;
        }
        IReadOnlyList<string> installed = ModelFolder.Languages(folder);
        List<string> expected = settings_.ExpectedLanguages.Where(installed.Contains).ToList();
        IReadOnlyList<string> candidates = expected.Count > 0 ? expected : installed;
        if (candidates.Count == 0)
        {
            return null;
        }
        string key = $"{book_.GetHashCode()}|{folder}|{string.Join("+", candidates)}";
        return (key, folder, candidates);
    }

    // Starts the detection for the current book and settings, unless the same one is already running or done.
    private void StartDetection()
    {
        var input = DetectionInput();
        if (input == null)
        {
            CancelDetection();
            return;
        }
        (string key, string folder, IReadOnlyList<string> candidates) = input.Value;
        if (detection_ != null && key == detectionKey_ && !detection_.IsFaulted && !detection_.IsCanceled)
        {
            return;
        }
        CancelDetection();
        BookSession book = book_!;
        var cancel = new CancellationTokenSource();
        detectionCancel_ = cancel;
        detectionKey_ = key;
        // A thread of its own below the normal priority: the page view and the thumbnails come first.
        detection_ = Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            return Detect(book, folder, candidates, cancel.Token);
        }, cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // A failure is seen by Recognize, which then detects again; nobody else waits for the task.
        detection_.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    // The first recognition in a process is slow: the code of the engine is compiled as it runs. When the app starts
    // without a book, a line of text is recognized in the background while the user picks one, so that the book does not
    // pay for it.
    private void StartWarmUp()
    {
        if (options_.Batch || options_.Paths.Count > 0)
        {
            return;
        }
        string? folder = settings_.ResolveModelFolder();
        if (folder == null)
        {
            return;
        }
        IReadOnlyList<string> installed = ModelFolder.Languages(folder);
        Task.Factory.StartNew(() =>
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            try
            {
                byte[] png;
                using (var stream = AssetLoader.Open(new Uri("avares://tesseract-reader/Assets/warmup.png")))
                using (var memory = new System.IO.MemoryStream())
                {
                    stream.CopyTo(memory);
                    png = memory.ToArray();
                }
                new LanguageDetector(folder).Detect(new[] { Pix.ReadMem(png) }, installed);
            }
            catch (Exception)
            {
                // Only a warm-up: whatever goes wrong here shows up again, with a message, when the book is recognized.
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void CancelDetection()
    {
        detectionCancel_?.Cancel();
        detectionCancel_ = null;
        detection_ = null;
        detectionKey_ = "";
    }

    // The detected languages for Recognize: from the background detection when it was made for the same input, otherwise
    // (or when it failed) detected now.
    private async Task<LanguageDetectionResult> DetectedLanguagesAsync(BookSession book, string folder,
                                                                       IReadOnlyList<string> candidates, CancellationToken token)
    {
        var input = DetectionInput();
        Task<LanguageDetectionResult>? early = input != null && input.Value.Key == detectionKey_ ? detection_ : null;
        if (early != null)
        {
            try
            {
                return await early.WaitAsync(token);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // The background detection failed or was cancelled: detect again below.
            }
        }
        return await Task.Run(() => Detect(book, folder, candidates, token), token);
    }

    private static LanguageDetectionResult Detect(BookSession book, string folder, IReadOnlyList<string> candidates,
                                                  CancellationToken token)
    {
        var pages = new LazyPages(book.Source, Math.Min(DetectionPages, book.Items.Count));
        return new LanguageDetector(folder).Detect(pages, candidates, token);
    }

    // The first pages of the book, read only when the detection gets to them: it usually needs two of them.
    private sealed class LazyPages(IPageSource source, int count) : IReadOnlyList<Pix>
    {
        public int Count => count;

        public Pix this[int index] => source.GetPage(index);

        public IEnumerator<Pix> GetEnumerator()
        {
            for (int i = 0; i < count; i++)
            {
                Pix? page = null;
                try
                {
                    page = source.GetPage(i);
                }
                catch (ImportException)
                {
                    // A page without an image is not a sample.
                }
                if (page != null)
                {
                    yield return page;
                }
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
