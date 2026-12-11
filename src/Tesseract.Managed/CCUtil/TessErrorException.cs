// Errors that upstream reports with ERRCODE::error(..., ABORT) (ccutil/errcode.h), which
// terminates the native process. The port throws this exception instead.

using System;

namespace Tesseract.CCUtil;

/// <summary>An internal consistency error that aborts native Tesseract.</summary>
internal sealed class TessErrorException : Exception
{
    public TessErrorException(string message)
        : base(message)
    {
    }
}
