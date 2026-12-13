using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Leptonica;
using Tesseract.Managed.Reader.Import;
using Tesseract.Managed.Reader.Views;

namespace Tesseract.Managed.Reader;

/// <summary>One entry of the thumbnail list.</summary>
public sealed class PageItem : INotifyPropertyChanged
{
    private Bitmap? thumbnail_;
    private string status_ = "";
    private IBrush statusBrush_ = Brushes.Gray;
    private double remaining_;
    private bool running_;

    public PageItem(int index)
    {
        Index = index;
    }

    public int Index { get; }

    public string Label => (Index + 1).ToString();

    public Bitmap? Thumbnail
    {
        get => thumbnail_;
        set => Set(ref thumbnail_, value, nameof(Thumbnail));
    }

    public string Status
    {
        get => status_;
        set => Set(ref status_, value, nameof(Status));
    }

    /// <summary>Why the recognition of the page failed, or null; shown when the page is chosen.</summary>
    public string? Error { get; set; }

    public IBrush StatusBrush
    {
        get => statusBrush_;
        set => Set(ref statusBrush_, value, nameof(StatusBrush));
    }

    /// <summary>The part of the page that is not recognized yet in the current run, 0 to 1; 0 outside a run.</summary>
    public double Remaining
    {
        get => remaining_;
        set => Set(ref remaining_, value, nameof(Remaining));
    }

    /// <summary>The page is being recognized now.</summary>
    public bool Running
    {
        get => running_;
        set => Set(ref running_, value, nameof(Running));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// The book that is open: the source of the pages, the list for the UI and the results of the recognition (per page).
/// </summary>
public sealed class BookSession : IDisposable
{
    // Twice the width on the screen, so that the thumbnails are sharp on a display with 200% scaling too.
    private const int ThumbnailWidth = 220;

    private readonly CancellationTokenSource thumbnailsCancel_ = new();

    // 1 for the pages whose thumbnail is made or being made.
    private readonly int[] thumbnailStarted_;

    /// <param name="source">The pages.</param>
    public BookSession(IPageSource source)
    {
        // Every read of a page (the viewer, the recognition, the thumbnails) makes the thumbnail if it is not there yet, so
        // the image of a big page is decoded once for both.
        inner_ = source;
        Source = new ThumbnailingSource(source, this);
        thumbnailStarted_ = new int[source.PageCount];
        Title = source.Name;
        for (int i = 0; i < source.PageCount; i++)
        {
            Items.Add(new PageItem(i));
        }
    }

    /// <summary>The pages of the book.</summary>
    public IPageSource Source { get; }

    // The source itself, for the thumbnails that are made on their own.
    private readonly IPageSource inner_;

    /// <summary>The title of the book; the user can edit it before export.</summary>
    public string Title { get; set; }

    public ObservableCollection<PageItem> Items { get; } = new();

    /// <summary>The recognized pages by index.</summary>
    public ConcurrentDictionary<int, OcrPage> Results { get; } = new();

    /// <summary>The languages that the results were recognized with.</summary>
    public string ResultLanguages { get; set; } = "";

    /// <summary>
    /// Browser only: the id of the book on the server of the site (the SHA-256 of its file), being computed; null when the
    /// book is not one file. The server recognizes such a book to the end, also when the page is closed.
    /// </summary>
    public Task<string?>? ServerId { get; set; }

    /// <summary>The file of the book when it is one file (PDF, DjVu, one image), for the server.</summary>
    public string? FilePath { get; set; }

    /// <summary>Holds the thumbnails back (true) or lets them go on (false); from any thread.</summary>
    public void PauseThumbnails(bool pause) => thumbnailsPaused_ = pause;

    private volatile bool thumbnailsPaused_;

    /// <summary>
    /// Makes the thumbnails one after the other and sets them on the items. Pages that were read for another reason already
    /// have theirs. On the desktop a thread of its own does it (the thread pool is busy while the book is recognized); the
    /// browser has one thread, so there the pages are taken in turns with the rest of the work of the page.
    /// </summary>
    public void StartThumbnails()
    {
        CancellationToken token = thumbnailsCancel_.Token;
        if (OperatingSystem.IsBrowser())
        {
            _ = MakeThumbnailsInTurnsAsync(token);
            return;
        }
        var thread = new Thread(() =>
        {
            // Below the page view: the page that the user clicked comes first.
            BackgroundThreads.SetPriority(ThreadPriority.BelowNormal);
            foreach (PageItem item in Items)
            {
                // While the viewer reads the page that was clicked, the thumbnails wait.
                while (thumbnailsPaused_ && !token.IsCancellationRequested)
                {
                    Thread.Sleep(10);
                }
                if (token.IsCancellationRequested)
                {
                    return;
                }
                MakeThumbnailOf(item);
            }
        })
        { IsBackground = true, Name = "Thumbnails" };
        thread.Start();
    }

    // The browser: one page, then a pause for the clicks, the drawing and the answers of the server.
    private async Task MakeThumbnailsInTurnsAsync(CancellationToken token)
    {
        foreach (PageItem item in Items)
        {
            await Task.Delay(ThumbnailPause, CancellationToken.None);
            // While the viewer or the recognition reads pages, the thumbnails wait (the recognition makes them anyway).
            while ((thumbnailsPaused_ || Recognizing) && !token.IsCancellationRequested)
            {
                await Task.Delay(100, CancellationToken.None);
            }
            if (token.IsCancellationRequested)
            {
                return;
            }
            MakeThumbnailOf(item);
        }
    }

    private const int ThumbnailPause = 30;

    /// <summary>True while the book is recognized; set by the view.</summary>
    public bool Recognizing { get; set; }

    private void MakeThumbnailOf(PageItem item)
    {
        if (Volatile.Read(ref thumbnailStarted_[item.Index]) != 0)
        {
            return;
        }
        try
        {
            // A small image of the page when the source can make one (big JPEG scans are decoded at a fraction of their size).
            MakeThumbnail(item.Index, inner_.GetThumbnail(item.Index, ThumbnailWidth));
        }
        catch (Exception e) when (e is ImportException or InvalidOperationException)
        {
            Dispatcher.UIThread.Post(() => item.Status = "no image");
        }
    }

    private void MakeThumbnail(int index, Pix page)
    {
        if (Interlocked.Exchange(ref thumbnailStarted_[index], 1) != 0)
        {
            return;
        }
        float scale = Math.Min(1f, (float)ThumbnailWidth / page.Width);
        Pix small = scale < 1f ? page.ConvertTo8(false).Scale(scale, scale) : page;
        WriteableBitmap bitmap = PixBitmap.ToBitmap(small);
        PageItem item = Items[index];
        Dispatcher.UIThread.Post(() => item.Thumbnail = bitmap);
    }

    // The source of the book that makes the thumbnail of each page it reads.
    private sealed class ThumbnailingSource(IPageSource inner, BookSession book) : IPageSource
    {
        public string Name => inner.Name;

        public string Description => inner.Description;

        public int PageCount => inner.PageCount;

        public Pix GetPage(int index)
        {
            Pix page = inner.GetPage(index);
            book.MakeThumbnail(index, page);
            return page;
        }

        public void Dispose() => inner.Dispose();
    }

    public void Dispose()
    {
        thumbnailsCancel_.Cancel();
        Source.Dispose();
    }
}
