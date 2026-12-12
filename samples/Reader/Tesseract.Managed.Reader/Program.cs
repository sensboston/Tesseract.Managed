// Tesseract.Managed Reader: open a scanned book (PDF, DjVu, a folder of images), recognize it on all cores, look at the result
// page by page and save it as FB2, EPUB or DOCX.
//
//   dotnet run --project samples/Reader/Tesseract.Managed.Reader
//   dotnet run --project samples/Reader/Tesseract.Managed.Reader -- book.pdf
//
// Runs on Windows, Linux and macOS (Avalonia). The options after the path are for smoke tests: see StartupOptions.

using System;
using Avalonia;

namespace Tesseract.Managed.Reader;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        App.Options = StartupOptions.Parse(args);
        App.CreateMainWindow = options => new MainWindow(options);
        int code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return code != 0 ? code : App.ExitCode;
    }

    // Also used by the XAML previewer of the IDE.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
                  .UsePlatformDetect()
                  .WithInterFont()
                  .LogToTrace();
}
