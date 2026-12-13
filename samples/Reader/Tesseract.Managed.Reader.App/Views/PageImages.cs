using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Leptonica;
using Tesseract.Managed.Reader.Import;

namespace Tesseract.Managed.Reader.Views;

/// <summary>A page ready to show: the bitmap (maybe smaller than the page) and the size of the page image in pixels.</summary>
public sealed record PageBitmap(WriteableBitmap Bitmap, int ImageWidth, int ImageHeight);

/// <summary>
/// The page images for the viewer, made on a thread of their own: the page that was asked for first, then its neighbours,
/// so that the next page is usually ready before it is clicked. The thread does not use the thread pool, which is busy
/// while the book is recognized. The browser has one thread: there the pages are made on it, in turns with the rest of the
/// work. The last pages are kept as bitmaps. A page larger than <see cref="MaxSide"/> pixels is
/// shown reduced (an A4 page at 600 ppi is 7000 pixels high), which is more than the screen needs even when zoomed.
/// </summary>
public sealed class PageImages : IDisposable
{
    private const int MaxSide = 5000;
    private const int Capacity = 5;

    private readonly Func<int, Pix> read_;
    private readonly int count_;
    private readonly Func<Bitmap, bool> isShown_;
    private readonly LinkedList<(int Index, PageBitmap Page)> cache_ = new();
    private readonly object lock_ = new();
    private readonly AutoResetEvent signal_ = new(false);
    private readonly Thread? thread_;
    private bool running_;
    private readonly Dictionary<int, string> failed_ = new();
    private int wanted_ = -1;
    private volatile bool stop_;
    private readonly Action<bool>? busy_;
    // The decoded image of the last page that was asked for: the book builder needs it too, and a page of a big scan is
    // slow to decode (JPEG 2000).
    private (int Index, Pix Image)? lastImage_;

    /// <param name="read">Reads a page image; called on the thread of this class.</param>
    /// <param name="count">The number of pages.</param>
    /// <param name="isShown">On the UI thread: whether a bitmap is on the screen, so that it is not disposed.</param>
    /// <param name="busy">Called with true before the page that was asked for is read and with false after it, on the
    /// thread of this class: other work that reads pages (the thumbnails) can wait meanwhile.</param>
    public PageImages(Func<int, Pix> read, int count, Func<Bitmap, bool> isShown, Action<bool>? busy = null)
    {
        read_ = read;
        count_ = count;
        isShown_ = isShown;
        busy_ = busy;
        if (!OperatingSystem.IsBrowser())
        {
            thread_ = new Thread(Run) { IsBackground = true, Name = "Page images" };
            thread_.Start();
        }
    }

    /// <summary>On the UI thread: a page that was asked for is ready.</summary>
    public event Action<int, PageBitmap>? Loaded;

    /// <summary>On the UI thread: a page that was asked for cannot be read.</summary>
    public event Action<int, string>? Failed;

    /// <summary>The page if it is ready, without waiting.</summary>
    public PageBitmap? TryGet(int index)
    {
        lock (lock_)
        {
            for (LinkedListNode<(int Index, PageBitmap Page)>? node = cache_.First; node != null; node = node.Next)
            {
                if (node.Value.Index == index)
                {
                    // The most recently used page goes first.
                    cache_.Remove(node);
                    cache_.AddFirst(node);
                    return node.Value.Page;
                }
            }
        }
        return null;
    }

    /// <summary>The decoded image of a page if it is the last one that was asked for and loaded; null otherwise.</summary>
    public Pix? ImageOf(int index)
    {
        lock (lock_)
        {
            return lastImage_ is { } last && last.Index == index ? last.Image : null;
        }
    }

    /// <summary>Asks for a page (and its neighbours); <see cref="Loaded"/> tells when it is ready.</summary>
    public void Request(int index)
    {
        lock (lock_)
        {
            wanted_ = index;
        }
        if (thread_ != null)
        {
            signal_.Set();
        }
        else if (!running_)
        {
            _ = RunInTurnsAsync();
        }
    }

    // The browser: the same order as Run, with a pause before each page for the clicks and the drawing.
    private async Task RunInTurnsAsync()
    {
        running_ = true;
        try
        {
            int wanted;
            do
            {
                wanted = wanted_;
                foreach (int index in new[] { wanted, wanted + 1, wanted - 1, wanted + 2 })
                {
                    await Task.Delay(index == wanted ? 1 : 50);
                    if (stop_ || wanted_ != wanted)
                    {
                        break;
                    }
                    if (index < 0 || index >= count_ || Contains(index))
                    {
                        continue;
                    }
                    // One thread: nothing else reads a page meanwhile, so the thumbnails need no pause (busy).
                    Load(index, index == wanted);
                }
            }
            while (!stop_ && wanted_ != wanted);
        }
        finally
        {
            running_ = false;
        }
    }

    private void Run()
    {
        // Above the recognition: the page that the user looks at comes first.
        BackgroundThreads.SetPriority(ThreadPriority.AboveNormal);
        while (!stop_)
        {
            signal_.WaitOne();
            int wanted;
            lock (lock_)
            {
                wanted = wanted_;
            }
            // The page itself, then the next ones and the one before, as long as no other page is asked for.
            foreach (int index in new[] { wanted, wanted + 1, wanted - 1, wanted + 2 })
            {
                if (stop_ || Volatile.Read(ref wanted_) != wanted)
                {
                    signal_.Set();
                    break;
                }
                if (index < 0 || index >= count_ || Contains(index))
                {
                    continue;
                }
                BackgroundThreads.SetPriority(index == wanted ? ThreadPriority.AboveNormal : ThreadPriority.BelowNormal);
                if (index == wanted)
                {
                    busy_?.Invoke(true);
                }
                try
                {
                    Load(index, index == wanted);
                }
                finally
                {
                    if (index == wanted)
                    {
                        busy_?.Invoke(false);
                    }
                }
            }
            BackgroundThreads.SetPriority(ThreadPriority.Normal);
        }
    }

    private bool Contains(int index)
    {
        lock (lock_)
        {
            if (failed_.TryGetValue(index, out string? error))
            {
                if (index == wanted_)
                {
                    Dispatcher.UIThread.Post(() => Failed?.Invoke(index, error));
                }
                return true;
            }
            foreach ((int i, PageBitmap _) in cache_)
            {
                if (i == index)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private void Load(int index, bool asked)
    {
        PageBitmap page;
        try
        {
            Pix image = read_(index);
            page = new PageBitmap(PixBitmap.ToBitmap(Reduce(image)), image.Width, image.Height);
            if (asked)
            {
                lock (lock_)
                {
                    lastImage_ = (index, image);
                }
            }
        }
        catch (Exception e) when (e is ImportException or InvalidOperationException)
        {
            lock (lock_)
            {
                failed_[index] = e.Message;
            }
            if (asked)
            {
                Dispatcher.UIThread.Post(() => Failed?.Invoke(index, e.Message));
            }
            return;
        }
        PageBitmap? evicted = null;
        lock (lock_)
        {
            cache_.AddFirst((index, page));
            if (cache_.Count > Capacity)
            {
                evicted = cache_.Last!.Value.Page;
                cache_.RemoveLast();
            }
        }
        Dispatcher.UIThread.Post(() =>
        {
            // A page that is still on the screen is left to the garbage collector.
            if (evicted != null && !isShown_(evicted.Bitmap))
            {
                evicted.Bitmap.Dispose();
            }
            Loaded?.Invoke(index, page);
        });
    }

    // The image for the screen: grey or color, at most MaxSide pixels on the long side.
    private static Pix Reduce(Pix image)
    {
        int side = Math.Max(image.Width, image.Height);
        if (side <= MaxSide)
        {
            return image;
        }
        float scale = (float)MaxSide / side;
        Pix source = image.Depth < 8 ? image.ConvertTo8(false) : image;
        return source.Scale(scale, scale);
    }

    public void Dispose()
    {
        stop_ = true;
        if (thread_ != null)
        {
            signal_.Set();
        }
    }
}
