using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Tesseract.Managed.Reader;

public partial class App : Application
{
    /// <summary>The command line of this run.</summary>
    public static StartupOptions Options { get; set; } = new();

    /// <summary>The exit code of the process: 1 when a batch run failed.</summary>
    public static int ExitCode { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(Options);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
