// Port of Tesseract 5.5.5 include/tesseract/ocrclass.h: ETEXT_DESC, the progress monitor that
// TessBaseAPI::Recognize passes to Tesseract::recog_all_words.
//
// Not ported: EANYCODE_CHAR and the text[] buffer (the old HP/Tesseract text output interface;
// nothing in the LSTM path writes to it), and the plain C function pointer PROGRESS_FUNC
// (progress_callback) is kept as a delegate.

using System;

namespace Tesseract.CCMain;

/// <summary>The monitor of the progress of a recognition (ocrclass.h: ETEXT_DESC).</summary>
public sealed class ETEXT_DESC
{
    /// <summary>Mirrors CANCEL_FUNC. Returns true to cancel.</summary>
    public delegate bool CancelFunc(object? cancel_this, int words);

    /// <summary>Mirrors PROGRESS_FUNC.</summary>
    public delegate bool ProgressFunc(int progress, int left, int right, int top, int bottom);

    /// <summary>Mirrors PROGRESS_FUNC2. The monitor-aware progress callback.</summary>
    public delegate bool ProgressFunc2(ETEXT_DESC monitor, int left, int right, int top, int bottom);

    /// <summary>Mirrors ETEXT_DESC::count, progress, more_to_come, ocr_alive, err_code.</summary>
    public short count;
    /// <summary>Mirrors ETEXT_DESC::progress of upstream.</summary>
    public short progress;
    /// <summary>Mirrors ETEXT_DESC::more_to_come of upstream.</summary>
    public sbyte more_to_come;
    /// <summary>Mirrors ETEXT_DESC::ocr_alive of upstream.</summary>
    public volatile sbyte ocr_alive;
    /// <summary>Mirrors ETEXT_DESC::err_code of upstream.</summary>
    public sbyte err_code;

    /// <summary>Mirrors ETEXT_DESC::cancel, progress_callback, progress_callback2, cancel_this.</summary>
    public CancelFunc? cancel;
    /// <summary>Mirrors ETEXT_DESC::progress_callback of upstream.</summary>
    public ProgressFunc? progress_callback;
    /// <summary>Mirrors ETEXT_DESC::progress_callback2 of upstream.</summary>
    public ProgressFunc2? progress_callback2;
    /// <summary>Mirrors ETEXT_DESC::cancel_this of upstream.</summary>
    public object? cancel_this;

    // ocrclass.h: ETEXT_DESC::end_time. A default value (zero ticks) means no deadline.
    private long end_time_ticks_;

    /// <summary>Mirrors ETEXT_DESC::ETEXT_DESC().</summary>
    public ETEXT_DESC()
    {
        progress_callback2 = default_progress_func;
        end_time_ticks_ = 0;
    }

    /// <summary>Mirrors ETEXT_DESC::set_deadline_msecs.</summary>
    public void set_deadline_msecs(int deadline_msecs)
    {
        if (deadline_msecs > 0)
        {
            end_time_ticks_ = System.Diagnostics.Stopwatch.GetTimestamp() +
                              deadline_msecs * (System.Diagnostics.Stopwatch.Frequency / 1000);
        }
    }

    /// <summary>Mirrors ETEXT_DESC::deadline_exceeded.</summary>
    public bool deadline_exceeded()
    {
        if (end_time_ticks_ == 0)
        {
            return false;
        }
        return System.Diagnostics.Stopwatch.GetTimestamp() > end_time_ticks_;
    }

    // ocrclass.h: ETEXT_DESC::default_progress_func.
    private static bool default_progress_func(ETEXT_DESC ths, int left, int right, int top, int bottom)
    {
        if (ths.progress_callback != null)
        {
            return ths.progress_callback(ths.progress, left, right, top, bottom);
        }
        return true;
    }
}
