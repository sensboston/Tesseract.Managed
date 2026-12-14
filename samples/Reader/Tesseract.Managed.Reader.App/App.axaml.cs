using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Tesseract.Managed.Reader;

public partial class App : Application
{
    /// <summary>The command line of this run.</summary>
    public static StartupOptions Options { get; set; } = new();

    /// <summary>The exit code of the process: 1 when a batch run failed.</summary>
    public static int ExitCode { get; set; }

    /// <summary>Makes the main window of the desktop head around a <see cref="MainView"/>; set by the desktop program.</summary>
    public static Func<StartupOptions, Window>? CreateMainWindow { get; set; }

    /// <summary>Keeps the screen on (true) or lets it go dark (false) while a book is recognized (browser head); null otherwise.</summary>
    public static Action<bool>? KeepAwake { get; set; }

    /// <summary>
    /// The SHA-256 of a file as 64 lowercase hex digits, by the crypto of the browser (browser head): many times faster than
    /// the one of .NET in WebAssembly. Null otherwise.
    /// </summary>
    public static Func<string, Task<string>>? HashFile { get; set; }

    /// <summary>
    /// Keeps the id and the file name of the book on the server of the site that is open (browser head), so that the page
    /// can open it again when it has to start again. Null otherwise.
    /// </summary>
    public static Action<string, string>? RememberBook { get; set; }

    /// <summary>
    /// True when the head reports the swipes itself (browser head: from the touch events of the page, which a phone browser
    /// delivers whole); the views then do not look for swipes in the pointer events.
    /// </summary>
    public static bool TouchSwipes { get; set; }

    /// <summary>A horizontal swipe reported by the head: -1 to the left (next page), +1 to the right.</summary>
    public static Action<int>? Swiped { get; set; }

    /// <summary>The server that recognizes the pages (browser head: the server of the site); null otherwise.</summary>
    public static Remote.IRemoteOcr? RemoteOcr { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CreateMainWindow != null)
        {
            desktop.MainWindow = CreateMainWindow(Options);
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            // The browser: the view is the whole page.
            single.MainView = new MainView(Options);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
