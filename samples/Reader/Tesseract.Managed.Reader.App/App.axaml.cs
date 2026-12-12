using System;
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

    /// <summary>
    /// Downloads models that are not there yet (browser: the best ones, on demand), reporting the progress as text; null on the
    /// desktop, where the models are files next to the program.
    /// </summary>
    public static Func<bool, Action<string>, System.Threading.Tasks.Task>? FetchModels { get; set; }

    /// <summary>A server that can recognize instead of this machine (browser head, when its site has one); null otherwise.</summary>
    public static Remote.IRemoteOcr? RemoteOcr { get; set; }

    /// <summary>Called on the UI thread once the view is the page (browser head).</summary>
    public static Action? ViewStarted { get; set; }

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
            ViewStarted?.Invoke();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
