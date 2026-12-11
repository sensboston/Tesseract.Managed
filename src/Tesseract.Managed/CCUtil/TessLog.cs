// Minimal port surface for tprintf from ccutil/tprintf.h and ccutil/tprintf.cpp,
// Tesseract 5.5.5. Diagnostic output is silent unless a consumer installs a sink.
//
// The sink is per async flow (AsyncLocal), not a process-wide static: engines and tests
// running in parallel must not see each other's diagnostics (no static
// mutable state). A sink set on a thread flows into tasks started from it.

using System;
using System.Threading;

namespace Tesseract.CCUtil;

/// <summary>Internal diagnostics used in place of upstream tprintf.</summary>
internal static class TessLog
{
    private static readonly AsyncLocal<Action<string>?> sink = new();

    internal static Action<string>? Sink
    {
        get => sink.Value;
        set => sink.Value = value;
    }

    /// <summary>tprintf from ccutil/tprintf.cpp.</summary>
    internal static void TPrintf(string message)
    {
        sink.Value?.Invoke(message);
    }
}
