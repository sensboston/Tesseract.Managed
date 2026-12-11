// The .NET facade (layer 2, M5.6 step B). No counterpart in upstream.
using System;

namespace Tesseract;

/// <summary>
/// The error of a facade operation that the engine reports (a model that cannot be loaded, an image that cannot be decoded,
/// a recognition that fails). The message is the text that layer 1 gives. Argument errors are not wrapped: they stay
/// <see cref="ArgumentException"/>.
/// </summary>
public class OcrException : Exception
{
    /// <summary>Makes the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public OcrException(string message)
        : base(message)
    {
    }

    /// <summary>Makes the exception with a message and the exception that caused it.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public OcrException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
