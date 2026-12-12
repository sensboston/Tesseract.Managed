using System;
using System.Threading;

namespace Tesseract.Managed.Reader.Views;

/// <summary>Helpers for the threads in the background.</summary>
public static class BackgroundThreads
{
    /// <summary>
    /// Sets the priority of the current thread, so that the page view and the thumbnails come before the language detection.
    /// The threads of a browser (web workers) have no priority: there it does nothing.
    /// </summary>
    public static void SetPriority(ThreadPriority priority)
    {
        if (!OperatingSystem.IsBrowser())
        {
            Thread.CurrentThread.Priority = priority;
        }
    }
}
