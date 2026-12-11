// The .NET facade (M7.2): the limits for untrusted input. No counterpart in upstream.
using System;
using System.Threading;

namespace Tesseract;

/// <summary>The limit that an <see cref="OcrLimitExceededException"/> reports.</summary>
public enum OcrLimit
{
    /// <summary>The number of pixels of an image, <see cref="OcrLimits.MaxImagePixels"/>.</summary>
    ImagePixels = 0,

    /// <summary>The width or the height of an image, <see cref="OcrLimits.MaxImageDimension"/>.</summary>
    ImageDimension = 1,

    /// <summary>The size of an encoded image, <see cref="OcrLimits.MaxInputBytes"/>.</summary>
    InputBytes = 2,

    /// <summary>The size of a .traineddata file, <see cref="OcrLimits.MaxModelBytes"/>.</summary>
    ModelBytes = 3,

    /// <summary>The time for one page, <see cref="OcrLimits.PageTimeout"/>.</summary>
    PageTimeout = 4,

    /// <summary>The number of pages of a multi-page input, <see cref="OcrLimits.MaxPages"/>.</summary>
    Pages = 5,
}

/// <summary>
/// The limits that keep untrusted input (images, .traineddata files, multi-page files) from using more memory or time than
/// the caller allows. Every limit is checked before the work that it guards (the header of an image is read before the
/// image is decoded, the size of a model file before it is read), and a limit that is hit throws an
/// <see cref="OcrLimitExceededException"/>. When no limit is hit the result is the same as without limits.
/// </summary>
/// <remarks>
/// <para>
/// The image limits and the timeout belong to the engine (<see cref="OcrOptions.Limits"/>); the model limit applies when the
/// model is loaded (the overloads of <see cref="OcrModel.Load(string, OcrLimits, string[])"/>; the other overloads use
/// <see cref="Default"/>). A model is loaded before any engine exists, so the two cannot share one place.
/// </para>
/// <para>
/// The timeout uses the deadline of the recognition monitor (the one of TessBaseApi.ProcessPages with a timeout), so it is
/// checked between words: the layout analysis of a page is not interrupted. Its time is bounded by the pixel limit.
/// </para>
/// </remarks>
public sealed record OcrLimits
{
    // The largest .traineddata of tessdata_best at the pinned commit is script/Latin, 101402885 bytes; 128 MiB leaves room
    // for a newer one.
    private const long DefaultMaxModelBytes = 128L * 1024 * 1024;

    // A buffer of a stream is one array, so the limit cannot be larger than this.
    internal const long MaxArrayBytes = 0x7FFFFFC7;

    /// <summary>
    /// The limits that an engine and a model load use when none are given: 2^28 pixels (16384 x 16384; Leptonica refuses a
    /// BMP with more than 4 * 10^8), 32767 pixels on a side (the limit of the thresholder of upstream), 256 MiB of encoded
    /// image, 128 MiB of model file, ten minutes for a page and ten thousand pages.
    /// </summary>
    public static OcrLimits Default { get; } = new OcrLimits();

    /// <summary>No limit at all (every number at its largest value and no timeout), for trusted input.</summary>
    public static OcrLimits None { get; } = new OcrLimits
    {
        MaxImagePixels = long.MaxValue,
        MaxImageDimension = int.MaxValue,
        MaxInputBytes = long.MaxValue,
        MaxModelBytes = long.MaxValue,
        PageTimeout = Timeout.InfiniteTimeSpan,
        MaxPages = int.MaxValue,
    };

    /// <summary>The most pixels (width times height) of an image. The default is 2^28.</summary>
    public long MaxImagePixels { get; init; } = 1L << 28;

    /// <summary>
    /// The largest width or height of an image. The default is 32767, which is also the limit of the thresholder (upstream
    /// fails on a larger image).
    /// </summary>
    public int MaxImageDimension { get; init; } = short.MaxValue;

    /// <summary>
    /// The most bytes of an encoded image (a file or a stream). The default is 256 MiB; a value above about 2 GiB is the
    /// same as 2 GiB, the size of one array.
    /// </summary>
    public long MaxInputBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The most bytes of one .traineddata file. The default is 128 MiB (the largest model of tessdata_best is 97 MiB).</summary>
    public long MaxModelBytes { get; init; } = DefaultMaxModelBytes;

    /// <summary>
    /// The time for the recognition of one page. <see cref="Timeout.InfiniteTimeSpan"/> or <see cref="TimeSpan.Zero"/> for no
    /// timeout; the default is ten minutes. A page that takes longer throws an <see cref="OcrLimitExceededException"/>
    /// (the engine stays usable).
    /// </summary>
    public TimeSpan PageTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The most pages of a multi-page input (<see cref="OcrEngine.RecognizePagesAsync"/>). The default is 10000.</summary>
    public int MaxPages { get; init; } = 10000;

    // The timeout in milliseconds for the monitor of the recognition; 0 for none.
    internal int PageTimeoutMilliseconds
    {
        get
        {
            if (PageTimeout <= TimeSpan.Zero)
            {
                return 0;
            }
            double milliseconds = Math.Ceiling(PageTimeout.TotalMilliseconds);
            return milliseconds >= int.MaxValue ? int.MaxValue : (int)milliseconds;
        }
    }

    // Throws ArgumentException when a value cannot be a limit.
    internal void Validate()
    {
        if (MaxImagePixels <= 0 || MaxImageDimension <= 0 || MaxInputBytes <= 0 || MaxModelBytes <= 0 || MaxPages <= 0)
        {
            throw new ArgumentException("Every limit must be positive.", "limits");
        }
        if (PageTimeout < TimeSpan.Zero && PageTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("The timeout is negative.", "limits");
        }
    }

    // The size of an image, checked against the limits.
    internal void CheckImage(long width, long height)
    {
        if (width > MaxImageDimension)
        {
            throw new OcrLimitExceededException(OcrLimit.ImageDimension, width, MaxImageDimension);
        }
        if (height > MaxImageDimension)
        {
            throw new OcrLimitExceededException(OcrLimit.ImageDimension, height, MaxImageDimension);
        }
        if (width * height > MaxImagePixels)
        {
            throw new OcrLimitExceededException(OcrLimit.ImagePixels, width * height, MaxImagePixels);
        }
    }

    // The size of an encoded image or of a model file.
    internal void CheckBytes(OcrLimit limit, long size, long allowed)
    {
        if (size > allowed)
        {
            throw new OcrLimitExceededException(limit, size, allowed);
        }
    }
}

/// <summary>
/// A limit of <see cref="OcrLimits"/> was exceeded. It is an <see cref="OcrException"/> that names the limit; the engine or the
/// model is not damaged.
/// </summary>
public sealed class OcrLimitExceededException : OcrException
{
    /// <summary>Makes the exception.</summary>
    /// <param name="limit">The limit.</param>
    /// <param name="actual">The value that exceeded it (the elapsed milliseconds for a timeout); -1 if it is not known.</param>
    /// <param name="allowed">The value of the limit (milliseconds for a timeout).</param>
    public OcrLimitExceededException(OcrLimit limit, long actual, long allowed)
        : base(Describe(limit, actual, allowed))
    {
        Limit = limit;
        Actual = actual;
        Allowed = allowed;
    }

    /// <summary>The limit that was exceeded.</summary>
    public OcrLimit Limit { get; }

    /// <summary>The value that exceeded the limit; -1 if it is not known.</summary>
    public long Actual { get; }

    /// <summary>The value of the limit.</summary>
    public long Allowed { get; }

    private static string Describe(OcrLimit limit, long actual, long allowed)
    {
        string what = limit switch
        {
            OcrLimit.ImagePixels => "pixels of the image",
            OcrLimit.ImageDimension => "pixels on a side of the image",
            OcrLimit.InputBytes => "bytes of the encoded image",
            OcrLimit.ModelBytes => "bytes of the model file",
            OcrLimit.PageTimeout => "milliseconds for the page",
            _ => "pages",
        };
        return "The limit of " + allowed.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + what +
               " is exceeded" + (actual < 0 ? "." : " (" + actual.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
    }
}
