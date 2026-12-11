// The guard around the image decoders of Leptonica.Managed. No counterpart in upstream.
//
// Upstream: pixRead, pixReadMem, pixReadTiff and findFileFormat return NULL (or an error code) for data that is not an
// image, and Tesseract then reports "cannot be read" or takes the file for a list of files. Since Leptonica.Managed 1.1.1 the
// readers end a malformed file only in the documented failures of the C functions: null, or LeptonicaException (and
// LeptonicaArgumentException for invalid input). This class turns exactly those into the NULL of upstream; any other
// exception (cancellation, an I/O error of the caller's stream, a bug) propagates.
using System;
using System.IO;
using Leptonica;

namespace Tesseract;

internal static class DecodeGuard
{
    // True for the failure of a decoder on data that is not an image (the C error path).
    internal static bool IsFailure(Exception exception)
    {
        return LeptCompat.IsCError(exception);
    }

    // The result of the decoder call, or null where the C function returns NULL.
    internal static T? CallOrNull<T>(Func<T?> call)
        where T : class
    {
        try
        {
            return call();
        }
        catch (Exception exception) when (IsFailure(exception))
        {
            return null;
        }
    }

    // The result of the decoder call, or the fallback where the C function returns an error.
    internal static bool Try(Func<bool> call, bool fallback)
    {
        try
        {
            return call();
        }
        catch (Exception exception) when (IsFailure(exception))
        {
            return fallback;
        }
    }
}
