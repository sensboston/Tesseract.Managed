using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Threading;
using Leptonica;
using Tesseract.Managed.Reader.Document;
using Tesseract.Managed.Reader.Import;
using Tesseract.Managed.Reader.Remote;
using Tesseract.Managed.Reader.Settings;
using Tesseract.Managed.Reader.Views;

namespace Tesseract.Managed.Reader;

// The language of the book is found in the background as soon as the book is open (and again when the languages or the models
// change), so that Recognize finds it ready instead of making the user wait for it. It also warms up the engine.
public partial class MainView
{
    private Task<LanguageDetectionResult>? detection_;
    private string detectionKey_ = "";
    private CancellationTokenSource? detectionCancel_;

    // What a detection depends on: the book, the folder of the models and the candidate languages. Null when there is
    // nothing to detect (no book, no models, or the languages are ticked by hand).
    private (string Key, string Folder, IReadOnlyList<string> Candidates)? DetectionInput()
    {
        string? folder = settings_.ResolveModelFolder();
        // A book that goes to the server of the site is detected there, from its file: the browser reads no pages for it.
        if (book_ == null || folder == null || !settings_.AutoLanguage || book_.ServerId != null)
        {
            return null;
        }
        IReadOnlyList<string> installed = ModelFolder.Languages(folder);
        IReadOnlyList<string> candidates = settings_.AutoCandidates(installed);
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
        IRemoteOcr? server = Server;
        bool best = UseBestModels;
        var cancel = new CancellationTokenSource();
        detectionCancel_ = cancel;
        detectionKey_ = key;
        // A thread of its own below the normal priority: the page view and the thumbnails come first. The browser has one
        // thread and detects on the server, so there it only waits for the answer.
        detection_ = OperatingSystem.IsBrowser()
            ? DetectAsync(book, folder, candidates, server, best, cancel.Token)
            : Task.Factory.StartNew(() =>
            {
                BackgroundThreads.SetPriority(ThreadPriority.BelowNormal);
                return DetectAsync(book, folder, candidates, server, best, cancel.Token).GetAwaiter().GetResult();
            }, cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // A failure is seen by Recognize, which then detects again; nobody else waits for the task.
        detection_.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        // The languages found are shown next to the language box as soon as they are known.
        Task<LanguageDetectionResult> task = detection_;
        task.ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (detection_ == task && settings_.AutoLanguage && recognizeCancel_ == null)
            {
                languages_ = string.Join("+", t.Result.Languages);
                UpdateLanguageText();
            }
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    // The first recognition in a process is slow: the code of the engine is compiled as it runs. When the app starts
    // without a book, a line of text is recognized in the background while the user picks one, so that the book does not
    // pay for it.
    private void StartWarmUp()
    {
        // The browser recognizes on the server: nothing to warm up there.
        if (options_.Batch || options_.Paths.Count > 0 || OperatingSystem.IsBrowser())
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
            BackgroundThreads.SetPriority(ThreadPriority.BelowNormal);
            try
            {
                byte[] png;
                using (var stream = AssetLoader.Open(new Uri("avares://Tesseract.Managed.Reader.App/Assets/warmup.png")))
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
        return await Task.Run(() => DetectAsync(book, folder, candidates, Server, UseBestModels, token), token);
    }

    // The pages sent to the server for the detection.
    private const int ServerDetectionPages = 4;

    private static async Task<LanguageDetectionResult> DetectAsync(BookSession book, string folder, IReadOnlyList<string> candidates,
                                                                   IRemoteOcr? server, bool best, CancellationToken token)
    {
        var pages = new SamplePages(book.Source);
        if (server != null)
        {
            var images = pages.Take(ServerDetectionPages).Select(RemoteOcrClient.Encode).ToList();
            return await server.DetectAsync(images, candidates, best, token);
        }
        return new LanguageDetector(folder).Detect(pages, candidates, token);
    }

}
